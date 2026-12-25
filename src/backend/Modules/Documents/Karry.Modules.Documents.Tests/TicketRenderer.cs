using System.Collections.Concurrent;
using Karry.Modules.Documents.Application;
using Karry.Modules.Documents.Domain;
using Karry.Modules.Documents.Infrastructure;

namespace Karry.Modules.Documents.Tests;

/// <summary>The real ticket renderer, keeping the verification address of each PDF (the token is only in its QR).</summary>
public sealed class TicketRenderer : IScaleTicketRenderer
{
    public ConcurrentQueue<Uri> Addresses { get; } = new();

    public byte[] Render(ScaleTicketContent content, Uri verification, TicketPrint print)
    {
        Addresses.Enqueue(verification);
        return ScaleTicketPdf.Render(content, verification, print);
    }
}
