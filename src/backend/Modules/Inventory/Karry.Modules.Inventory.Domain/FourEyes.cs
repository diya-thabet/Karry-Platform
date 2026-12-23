namespace Karry.Modules.Inventory.Domain;

/// <summary>What one person submits another decides.</summary>
public static class FourEyes
{
    /// <summary>
    /// Whatever the role, the person who submitted does not decide; someone unknown does not either, nor when nobody is
    /// known to have submitted it.
    /// </summary>
    public static bool MayDecide(string? actor, string? submittedBy) => actor is not null && submittedBy is not null && actor != submittedBy;
}
