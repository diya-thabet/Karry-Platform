using Karry.BuildingBlocks.Sync;
using Karry.Modules.Fuel.Domain;

namespace Karry.Modules.Fuel.Application;

/// <summary>A signed fuel record on its way in: the command that brought it, the storage it names, and the upload's transaction.</summary>
internal sealed record FuelUpload(VerifiedCommand Command, FuelStorage Storage, ISyncTransaction Transaction);
