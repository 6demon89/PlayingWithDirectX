using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using Vortice.D3DCompiler;

namespace DataGathering.Charts.Rendering;

/// <summary>
/// Compiles and caches embedded HLSL shader bytecode so consuming applications
/// need zero loose shader files on disk and multiple chart controls initialize instantaneously.
/// </summary>
public static class ShaderLibrary
{
    private static readonly ConcurrentDictionary<string, byte[]> BytecodeCache = new(StringComparer.Ordinal);
    private static readonly Assembly ShaderAssembly = typeof(ShaderLibrary).Assembly;

    public static byte[] GetBytecode(string shaderFileName, string entryPoint, string profile)
    {
        string cacheKey = $"{shaderFileName}|{entryPoint}|{profile}";
        return BytecodeCache.GetOrAdd(cacheKey, _ => CompileEmbeddedShader(shaderFileName, entryPoint, profile));
    }

    private static byte[] CompileEmbeddedShader(string shaderFileName, string entryPoint, string profile)
    {
        string resourceSuffix = $".Shaders.{shaderFileName}";
        string? resourceName = ShaderAssembly
            .GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(resourceSuffix, StringComparison.OrdinalIgnoreCase));

        if (resourceName is null)
            throw new FileNotFoundException($"Embedded shader resource '{shaderFileName}' was not found in assembly '{ShaderAssembly.GetName().Name}'.");

        using Stream stream = ShaderAssembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Failed to open embedded shader stream '{resourceName}'.");
        using var reader = new StreamReader(stream);
        string source = reader.ReadToEnd();

        ReadOnlyMemory<byte> bytecode = Compiler.Compile(source, entryPoint, shaderFileName, profile);
        return bytecode.ToArray();
    }
}

