using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace Everywhere.Mods.Speech.SherpaOnnx.Tests;

internal static class ModReflection
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Assembly GetLoadedAssembly(string simpleName)
    {
        foreach (var alc in AssemblyLoadContext.All)
        {
            if (!alc.IsCollectible) continue;

            foreach (var assembly in alc.Assemblies)
            {
                if (string.Equals(assembly.GetName().Name, simpleName, StringComparison.OrdinalIgnoreCase))
                {
                    return assembly;
                }
            }
        }

        throw new InvalidOperationException($"Collectible mod assembly '{simpleName}' is not currently loaded.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Type GetType(string assemblySimpleName, string fullTypeName)
    {
        var assembly = GetLoadedAssembly(assemblySimpleName);
        return assembly.GetType(fullTypeName, throwOnError: true)!;
    }
}
