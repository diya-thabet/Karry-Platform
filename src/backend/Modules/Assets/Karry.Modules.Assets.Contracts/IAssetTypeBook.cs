namespace Karry.Modules.Assets.Contracts;

/// <summary>The machine types of the asset registry, for modules that describe what applies to which machine.</summary>
public interface IAssetTypeBook
{
    bool Knows(string typeCode);
}
