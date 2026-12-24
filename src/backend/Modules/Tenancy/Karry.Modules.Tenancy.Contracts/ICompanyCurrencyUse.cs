namespace Karry.Modules.Tenancy.Contracts;

/// <summary>
/// Asked of every module that keeps amounts in the company's currency, before that currency changes (ADR-0060 §14).
/// None may be loaded: then nothing is kept, and the change is free. Read as the current tenant (RLS).
/// </summary>
public interface ICompanyCurrencyUse
{
    /// <summary>Whether something that follows the company's currency is worth money in another one than <paramref name="currency"/> (ISO 4217).</summary>
    Task<bool> IsValuedInAnotherAsync(string currency, CancellationToken cancellationToken);
}
