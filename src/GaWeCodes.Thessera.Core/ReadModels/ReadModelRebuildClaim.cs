namespace GaWeCodes.Thessera.Core.ReadModels;

/// <summary>
/// A rebuild marker taken over after its owner stopped renewing it.
/// </summary>
/// <param name="AggregateName">The aggregate whose read model was being rebuilt.</param>
/// <param name="IsDraining">
/// <see langword="true"/> if the rebuild had already swapped or aborted, so only the parked
/// projections are left; <see langword="false"/> if the shadow still has to be discarded.
/// </param>
public sealed record ReadModelRebuildClaim(string AggregateName, bool IsDraining);
