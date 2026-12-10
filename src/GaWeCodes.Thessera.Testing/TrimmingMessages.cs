
namespace GaWeCodes.Thessera.Testing;

internal static class TrimmingMessages
{
    internal const string AssemblyScanning =
        "The verification discovers aggregates, domain events and integration events by scanning the "
        + "assemblies the test names. Trimming removes types that are reached only this way, so the "
        + "verification silently covers less than the domain model holds. Run the tests without "
        + "PublishTrimmed.";

    internal const string DynamicGenerics =
        "The persisted shape is read through System.Text.Json's reflection-based metadata, which builds "
        + "generic converters at run time. Native AOT cannot create instantiations it has not seen "
        + "statically. Run the tests without PublishAot.";

    internal const string TypedKeyReflection =
        "Typed entity keys are read through reflection over IEntityKey<TValue> and through an expression tree that " +
        "is compiled at run time. Trimming removes the value property that the accessor reads and ahead-of-time " +
        "compilation cannot build the generic accessor at all, so the metadata cannot be built. Run the tests " +
        "without PublishTrimmed and without PublishAot.";
}
