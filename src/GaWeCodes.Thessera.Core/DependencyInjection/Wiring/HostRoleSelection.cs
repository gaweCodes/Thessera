namespace GaWeCodes.Thessera.Core.DependencyInjection.Wiring;

internal sealed class HostRoleSelection
{
    public bool RunsAsMaintenanceJob { get; private set; }

    public void SelectMaintenanceJob() => RunsAsMaintenanceJob = true;
}
