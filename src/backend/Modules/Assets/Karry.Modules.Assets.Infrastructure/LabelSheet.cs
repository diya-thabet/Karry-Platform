using Karry.BuildingBlocks.Labels;
using Karry.Modules.Assets.Application;
using Karry.Modules.Assets.Domain;

namespace Karry.Modules.Assets.Infrastructure;

/// <summary>The labels of machines: the QR code of the asset's label, its code, name and plate or serial number (ADR-0026).</summary>
internal sealed class LabelSheet : ILabelSheet
{
    public byte[] Render(IReadOnlyList<Asset> assets, int skip)
    {
        ArgumentNullException.ThrowIfNull(assets);
        return QrLabelSheet.Render(
            [.. assets.Select(asset => new LabelFace(AssetLabels.Text(asset.LabelToken), asset.Code, asset.Name, asset.Plate ?? asset.SerialNumber))],
            skip);
    }
}
