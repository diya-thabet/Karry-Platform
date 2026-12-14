using Karry.Modules.Assets.Contracts;
using Karry.Modules.Assets.Domain;

namespace Karry.Modules.Assets.Infrastructure;

internal sealed class AssetTypeBook : IAssetTypeBook
{
    public bool Knows(string typeCode) => AssetTypes.Find(typeCode) is not null;
}
