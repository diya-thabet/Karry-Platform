using Karry.Modules.Trust.Application;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Karry.Modules.Trust.Tests.TrustSql;

namespace Karry.Modules.Trust.Tests;

/// <summary>The auditor's command line on a real ledger, and the recorded checks nobody can change (US-P1-AUD-03).</summary>
public sealed partial class LedgerIntegrationTests
{
    [Fact]
    [Trait("Story", "US-P1-AUD-03")]
    public async Task The_cli_reports_an_intact_chain_with_exit_code_0()
    {
        await SaveBlastAsync(TenantA, 1);
        await SaveBlastAsync(TenantA, 2);
        await SaveBlastAsync(TenantA, 3);

        var (exit, output) = await CliAsync("verify", "--tenant", TenantA.ToString(), "--connection", database.App);

        exit.Should().Be(0);
        output.Should().StartWith($"OK tenant {TenantA}: 3 entries, head ");
    }

    [Fact]
    [Trait("Story", "US-P1-AUD-03")]
    [Trait("TestCase", "TC-P1-AUD-003")]
    public async Task A_row_altered_by_a_superuser_is_reported_at_its_exact_sequence()
    {
        await SaveBlastAsync(TenantA, 1);
        await SaveBlastAsync(TenantA, 2);
        await SaveBlastAsync(TenantA, 3);

        // Only a superuser can get past the triggers (by disabling them for the session): the chain still exposes it.
        await ExecuteAsync(database.Admin,
            """
            SET session_replication_role = replica;
            UPDATE audit.ledger_entries SET payload = replace(payload, '"tonnes":2', '"tonnes":20') WHERE seq = 2;
            """);

        var (exit, output) = await CliAsync("verify", "--tenant", TenantA.ToString(), "--connection", database.App);

        exit.Should().Be(1);
        output.Should().Contain("first broken sequence 2").And.Contain("payload does not match its hash").And.Contain("1 entries verified before it");
    }

    [Fact]
    [Trait("Story", "US-P1-AUD-03")]
    [Trait("TestCase", "TC-P1-AUD-003")]
    public async Task A_deleted_row_is_reported_as_a_missing_sequence()
    {
        await SaveBlastAsync(TenantA, 1);
        await SaveBlastAsync(TenantA, 2);
        await SaveBlastAsync(TenantA, 3);
        await ExecuteAsync(database.Admin, "SET session_replication_role = replica; DELETE FROM audit.ledger_entries WHERE seq = 2;");

        var (exit, output) = await CliAsync("verify", "--tenant", TenantA.ToString(), "--connection", database.App);

        exit.Should().Be(1);
        output.Should().Contain("first broken sequence 2").And.Contain("sequence 2 is missing");
    }

    [Theory]
    [Trait("Story", "US-P1-AUD-03")]
    [InlineData]
    [InlineData("verify")]
    [InlineData("verify", "--tenant", "not-a-uuid")]
    [InlineData("verify", "--tenant", "00000000-0000-0000-0000-000000000000")]
    [InlineData("check", "--tenant", "01970000-0000-7000-8000-00000000000a")]
    [InlineData("verify", "--tenant")]
    public async Task Invalid_arguments_exit_with_code_2(params string[] args) =>
        (await CliAsync(args)).Exit.Should().Be(2);

    [Fact]
    [Trait("Story", "US-P1-AUD-03")]
    public async Task Without_a_connection_nor_its_environment_variable_the_auditor_is_told_how_to_give_one()
    {
        Environment.GetEnvironmentVariable(Karry.Tools.LedgerVerifier.LedgerVerifierCli.ConnectionVariable).Should().BeNull("the test runs without it");

        var (exit, output) = await CliAsync("verify", "--tenant", TenantA.ToString());

        exit.Should().Be(2);
        output.Should().Contain("--connection").And.Contain(Karry.Tools.LedgerVerifier.LedgerVerifierCli.ConnectionVariable);
    }

    [Fact]
    [Trait("Story", "US-P1-AUD-03")]
    public async Task The_shipped_executable_prints_its_usage_and_exits_2_on_a_wrong_command()
    {
        var entry = typeof(Karry.Tools.LedgerVerifier.LedgerVerifierCli).Assembly.EntryPoint!;
        string[] args = ["check"];

        var exit = await Task.Run(() => entry.Invoke(null, [args]) switch
        {
            int code => code,
            Task<int> task => task.GetAwaiter().GetResult(),
            var other => throw new InvalidOperationException($"Unexpected entry point result {other}."),
        });

        exit.Should().Be(2, "karry-ledger runs the same CLI as the tests");
    }

    [Theory]
    [Trait("Story", "US-P1-AUD-03")]
    [InlineData("UPDATE audit.verifications SET valid = true")]
    [InlineData("DELETE FROM audit.verifications")]
    [InlineData("TRUNCATE audit.verifications")]
    public async Task Nobody_can_change_or_delete_a_recorded_integrity_check(string sql)
    {
        await using (var scope = Scope(TenantA))
        {
            await scope.ServiceProvider.GetRequiredService<IVerificationRecords>().RecordAsync(
                new RecordedVerification(new LedgerVerificationReport(false, 7, 3, "entry 3 was altered", null, null, clock.GetUtcNow()), "user-1"),
                TestContext.Current.CancellationToken);
        }

        foreach (var role in new[] { database.App, database.Owner })
        {
            var act = () => ExecuteAsync(role, $"SET app.tenant_id = '{TenantA}'; {sql}");
            (await act.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        }

        (await ScalarAsync<bool>(database.Admin, "SELECT valid FROM audit.verifications")).Should().BeFalse();
    }

    private static async Task<(int Exit, string Output)> CliAsync(params string[] args)
    {
        await using var output = new StringWriter();
        var exit = await Karry.Tools.LedgerVerifier.LedgerVerifierCli.RunAsync(args, output, TestContext.Current.CancellationToken);
        return (exit, output.ToString());
    }
}
