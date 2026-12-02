using CsCheck;
using Karry.Modules.Weighbridge.Domain;
using Karry.SharedKernel.Tenancy;
using Microsoft.Extensions.Time.Testing;

namespace Karry.Modules.Weighbridge.Tests;

/// <summary>
/// ADR-0043 §3: random interleavings of three desks of one site: reserving blocks, issuing tickets online and offline,
/// going offline and online, syncing in any order, voiding what a block has left. Whatever happens, every number the
/// site handed out is issued exactly once or voided, and a desk's tickets carry increasing numbers in its issue order.
/// </summary>
public sealed class NumberingModelTests
{
    private const int Runs = 10_000;

    private enum Step
    {
        Reserve,
        Issue,
        GoOffline,
        GoOnline,
        Void,
    }

    private static readonly Gen<(Step Step, int Desk, int Size)> Operation =
        Gen.Select(Gen.Enum<Step>(), Gen.Int[0, 2], Gen.Int[1, 6]);

    [Fact]
    public void Every_number_is_issued_once_or_voided_and_each_desk_issues_in_order()
    {
        Gen.Select(Gen.Enum<NumberingPolicy>(), Operation.Array[1, 60]).Sample((policy, operations) =>
        {
            var site = new Site(policy);
            foreach (var (step, desk, size) in operations)
            {
                site.Apply(step, site.Desks[desk], size);
            }

            site.CloseDay();
            site.AssertSequence();
        }, iter: Runs);
    }

    [Fact]
    public void A_block_takes_its_numbers_in_order_once_and_only_from_its_desk()
    {
        var (clock, counter) = (new FakeTimeProvider(), SiteTicketCounter.Start(new TenantId(Guid.CreateVersion7()), Guid.CreateVersion7()));
        var desk = Guid.CreateVersion7();
        var block = counter.Reserve(clock, new BlockRequest(desk, 3, "desk")).Value;

        block.Consume(clock, desk, 2).Error!.Code.Should().Be("weighbridge.number_out_of_order");
        block.Consume(clock, Guid.CreateVersion7(), 1).Error!.Code.Should().Be("weighbridge.block_other_device");
        block.Consume(clock, desk, 1).Value.Should().Be(1);
        block.Consume(clock, desk, 1).Error!.Code.Should().Be("weighbridge.number_out_of_order", "a number is issued once");
        block.VoidRest(clock, "desk retired", "admin").Value.Should().Be(new VoidRange(block.Id, block.SiteId, 2, 3, "desk retired"));
        block.Consume(clock, desk, 2).IsSuccess.Should().BeFalse("voided numbers are never issued");
        counter.Reserve(clock, new BlockRequest(desk, 2, "desk")).Value.First.Should().Be(4, "a voided range is never handed out again");
    }

    [Fact]
    public void Without_a_number_left_a_desk_issues_a_provisional_number_only_when_the_company_allows_it()
    {
        NumberingRules.SourceFor(NumberingPolicy.OnlineOnly, 3).Should().Be(NumberSource.Block);
        NumberingRules.SourceFor(NumberingPolicy.OnlineOnly, 0).Should().Be(NumberSource.Refused);
        NumberingRules.SourceFor(NumberingPolicy.ProvisionalAllowed, 0).Should().Be(NumberSource.Provisional);
        NumberingRules.Provisional(Guid.Parse("0a1b2c3d-0000-7000-8000-000000000000"), 42).Should().Be("P-0A1B2C3D-42");
    }

    [Fact]
    public void Block_sizes_and_void_reasons_are_checked()
    {
        var (clock, counter) = (new FakeTimeProvider(), SiteTicketCounter.Start(new TenantId(Guid.CreateVersion7()), Guid.CreateVersion7()));
        counter.Reserve(clock, new BlockRequest(Guid.CreateVersion7(), 0, null)).Error.Should().Be(NumberingRules.SizeInvalid);
        counter.Reserve(clock, new BlockRequest(Guid.CreateVersion7(), SiteTicketCounter.MaxBlockSize + 1, null)).Error.Should().Be(NumberingRules.SizeInvalid);
        var block = counter.Reserve(clock, new BlockRequest(Guid.CreateVersion7(), 2, null)).Value;
        block.VoidRest(clock, "  ", null).Error.Should().Be(NumberingRules.ReasonInvalid);
        counter.Next.Should().Be(3, "a refused request reserves nothing");
    }

    /// <summary>The server's state of one site, and its three desks.</summary>
    private sealed class Site
    {
        private readonly FakeTimeProvider clock = new();
        private readonly SiteTicketCounter counter = SiteTicketCounter.Start(new TenantId(Guid.CreateVersion7()), Guid.CreateVersion7());
        private readonly Dictionary<NumberBlockId, NumberBlock> blocks = [];
        private readonly Dictionary<long, (Guid Desk, long Sequence)> issued = [];
        private readonly List<VoidRange> voided = [];

        public Site(NumberingPolicy policy)
        {
            Policy = policy;
            Desks = [new Desk(), new Desk(), new Desk()];
        }

        public NumberingPolicy Policy { get; }

        public Desk[] Desks { get; }

        public void Apply(Step step, Desk desk, int size)
        {
            switch (step)
            {
                case Step.Reserve when desk.Online:
                    Reserve(desk, size);
                    break;
                case Step.Issue:
                    Issue(desk, size);
                    break;
                case Step.GoOffline:
                    desk.Online = false;
                    break;
                case Step.GoOnline:
                    desk.Online = true;
                    Sync(desk);
                    break;
                case Step.Void when desk.Online:
                    Sync(desk);
                    VoidBlocks(desk, "desk closed");
                    break;
            }
        }

        /// <summary>End of the day: every desk back online and synced, every open block voided.</summary>
        public void CloseDay()
        {
            foreach (var desk in Desks)
            {
                desk.Online = true;
                Sync(desk);
                VoidBlocks(desk, "day closed");
            }
        }

        public void AssertSequence()
        {
            var voidedNumbers = voided.SelectMany(v => Enumerable.Range(0, (int)(v.Last - v.First + 1)).Select(i => v.First + i)).ToList();
            voidedNumbers.Should().OnlyHaveUniqueItems("a number is voided once");
            voidedNumbers.Should().NotIntersectWith(issued.Keys, "a voided number is never issued");
            var handedOut = Enumerable.Range(1, (int)(counter.Next - 1)).Select(n => (long)n);
            issued.Keys.Concat(voidedNumbers).Should().BeEquivalentTo(handedOut, "every number handed out is issued once or voided: no gap");
            foreach (var desk in Desks)
            {
                var numbers = issued.Where(i => i.Value.Desk == desk.Id).OrderBy(i => i.Value.Sequence).Select(i => i.Key).ToList();
                numbers.Should().BeInAscendingOrder("a desk's tickets carry increasing numbers in its issue order");
                numbers.Should().HaveCount((int)desk.Sequence, "every ticket the desk issued got a final number");
            }
        }

        private void Reserve(Desk desk, int size)
        {
            var block = counter.Reserve(clock, new BlockRequest(desk.Id, size, "desk")).Value;
            blocks[block.Id] = block;
            desk.Blocks.Enqueue((block.Id, block.First, block.Last));
        }

        /// <summary>
        /// A ticket at the desk: the next number of its block (an online desk without one reserves a block first), else a
        /// provisional number when the company allows it, else refused.
        /// </summary>
        private void Issue(Desk desk, int blockSize)
        {
            if (desk.NumbersLeft == 0 && desk.Online)
            {
                Reserve(desk, blockSize);
            }

            switch (NumberingRules.SourceFor(Policy, desk.NumbersLeft))
            {
                case NumberSource.Block:
                    desk.Pending.Add(new Issued(++desk.Sequence, desk.TakeNumber(), null));
                    break;
                case NumberSource.Provisional:
                    desk.Sequence++;
                    desk.Pending.Add(new Issued(desk.Sequence, null, NumberingRules.Provisional(desk.Id, desk.Sequence)));
                    break;
                case NumberSource.Refused:
                    return;
            }

            if (desk.Online)
            {
                Sync(desk);
            }
        }

        /// <summary>The desk's tickets reach the server in its issue order: block numbers are consumed, provisional ones renumbered.</summary>
        private void Sync(Desk desk)
        {
            var pending = desk.Pending.OrderBy(p => p.Sequence).ToList();
            desk.Pending.Clear();
            foreach (var ticket in pending.Where(t => t.Number is not null))
            {
                Consume(desk, ticket);
            }

            var provisional = pending.Where(t => t.Number is null).Select(t => new ProvisionalTicket(desk.Id, t.Sequence, t.Provisional!)).ToList();
            Renumber(desk, provisional);
        }

        /// <summary>A ticket numbered from the desk's block: the block takes that number, in order.</summary>
        private void Consume(Desk desk, Issued ticket)
        {
            var number = ticket.Number!.Value;
            var block = blocks.Values.Single(b => b.DeviceId == desk.Id && number >= b.First && number <= b.Last);
            block.Consume(clock, desk.Id, number).IsSuccess.Should().BeTrue("a desk consumes its block in order");
            Record(number, desk, ticket.Sequence);
        }

        /// <summary>The desk's provisional tickets get final numbers, in its issue order.</summary>
        private void Renumber(Desk desk, List<ProvisionalTicket> provisional)
        {
            if (provisional.Count == 0)
            {
                return;
            }

            var (block, numbers) = NumberingRules.Renumber(clock, counter, provisional).Value;
            blocks[block.Id] = block;
            foreach (var renumbered in numbers)
            {
                Record(renumbered.Number, desk, renumbered.Ticket.DeviceSequence);
            }
        }

        private void VoidBlocks(Desk desk, string reason)
        {
            foreach (var block in blocks.Values.Where(b => b.DeviceId == desk.Id && b.Status == NumberBlockStatus.Open))
            {
                voided.Add(block.VoidRest(clock, reason, "desk").Value);
            }

            desk.Blocks.Clear();
        }

        private void Record(long number, Desk desk, long sequence) =>
            issued.TryAdd(number, (desk.Id, sequence)).Should().BeTrue($"number {number} is issued once");
    }

    /// <summary>A desk's own view: its blocks in order, the next number of the first, the tickets not yet synced.</summary>
    private sealed class Desk
    {
        private long next;

        public Guid Id { get; } = Guid.CreateVersion7();

        public bool Online { get; set; } = true;

        public long Sequence { get; set; }

        public Queue<(NumberBlockId Block, long First, long Last)> Blocks { get; } = new();

        public List<Issued> Pending { get; } = [];

        public long NumbersLeft => Blocks.Sum(b => b.Last - Math.Max(b.First, next) + 1);

        public long TakeNumber()
        {
            var (_, first, last) = Blocks.Peek();
            var number = Math.Max(first, next);
            next = number + 1;
            if (next > last)
            {
                Blocks.Dequeue();
            }

            return number;
        }
    }

    private sealed record Issued(long Sequence, long? Number, string? Provisional);
}
