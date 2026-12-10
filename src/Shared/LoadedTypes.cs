using System.Reflection;

namespace GaWeCodes.Thessera;

internal static class LoadedTypes
{
    internal static Type[] Of(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            throw new InvalidOperationException(
                $"The types of assembly '{assembly.FullName}' could not be loaded. " +
                "The most common cause is a missing package reference.",
                exception);
        }
    }
}
