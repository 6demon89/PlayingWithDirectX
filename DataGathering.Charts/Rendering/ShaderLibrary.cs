// ============================================================================
// File: ShaderLibrary.cs
// Role: Loads the embedded .hlsl GPU shader files bundled inside the compiled
//       assembly, compiles each entry point (vertex or pixel shader) into
//       Direct3D bytecode via Vortice.D3DCompiler, and caches the result in
//       memory so subsequent chart instances start up instantaneously.
// Connections: Compiles Area.hlsl, Bar.hlsl, Grid.hlsl, Lines.hlsl, and
//       Scatter.hlsl for the Direct3D 11 chart renderer.
// ============================================================================

using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using Vortice.D3DCompiler;

namespace DataGathering.Charts.Rendering;

/// <summary>
/// Compiles and caches embedded HLSL shader bytecode so consuming applications
/// need zero loose shader files on disk and multiple chart controls initialize instantaneously.
/// <c>static class</c> means there is only one shared cache across the entire process.
/// </summary>
public static class ShaderLibrary
{
    /// <summary>
    /// Thread-safe dictionary mapping <c>"fileName|entryPoint|profile"</c> to compiled DXBC shader bytes.
    /// </summary>
    private static readonly ConcurrentDictionary<string, byte[]> BytecodeCache = new(StringComparer.Ordinal);

    /// <summary>
    /// Reflection reference to the <c>DataGathering.Charts</c> assembly where the <c>.hlsl</c> files are embedded as resources.
    /// </summary>
    private static readonly Assembly ShaderAssembly = typeof(ShaderLibrary).Assembly;

    /// <summary>
    /// Returns compiled Direct3D shader bytecode for a given embedded HLSL file, entry-point function, and shader model profile,
    /// compiling on first request and returning the cached byte array thereafter.
    /// </summary>
    /// <param name="shaderFileName">Filename inside the <c>Shaders</c> folder (e.g., <c>"Lines.hlsl"</c>).</param>
    /// <param name="entryPoint">HLSL function name to compile (e.g., <c>"VSLineThick"</c> or <c>"PSLineThick"</c>).</param>
    /// <param name="profile">Target shader profile (e.g., <c>"vs_5_0"</c> for Vertex Shader 5.0 or <c>"ps_5_0"</c> for Pixel Shader 5.0).</param>
    /// <returns>The compiled DXBC bytecode array ready to pass to <c>ID3D11Device.CreateVertexShader</c> or <c>CreatePixelShader</c>.</returns>
    public static byte[] GetBytecode(string shaderFileName, string entryPoint, string profile)
    {
        // Build a unique cache key combining file, function name, and target profile.
        string cacheKey = $"{shaderFileName}|{entryPoint}|{profile}";
        // Atomically return the cached bytecode, or compile it once via the lambda (=>) if missing.
        return BytecodeCache.GetOrAdd(cacheKey, _ => CompileEmbeddedShader(shaderFileName, entryPoint, profile));
    }

    /// <summary>
    /// Reads an embedded <c>.hlsl</c> text resource from the assembly manifest and compiles it into GPU bytecode.
    /// </summary>
    /// <param name="shaderFileName">Shader filename (e.g., <c>"Area.hlsl"</c>).</param>
    /// <param name="entryPoint">Entry-point function inside that shader file.</param>
    /// <param name="profile">HLSL compiler profile (<c>"vs_5_0"</c>, <c>"ps_5_0"</c>, etc.).</param>
    /// <returns>Compiled shader bytecode as a <c>byte[]</c>.</returns>
    private static byte[] CompileEmbeddedShader(string shaderFileName, string entryPoint, string profile)
    {
        // Locate the full embedded resource name ending with ".Shaders.<shaderFileName>".
        string resourceSuffix = $".Shaders.{shaderFileName}";
        string? resourceName = ShaderAssembly
            .GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(resourceSuffix, StringComparison.OrdinalIgnoreCase));

        // Fail clearly if the .hlsl file was not embedded into the assembly at build time.
        if (resourceName is null)
            throw new FileNotFoundException($"Embedded shader resource '{shaderFileName}' was not found in assembly '{ShaderAssembly.GetName().Name}'.");

        // Open and read the embedded HLSL source code text; 'using' guarantees the stream/reader close afterward.
        using Stream stream = ShaderAssembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Failed to open embedded shader stream '{resourceName}'.");
        using var reader = new StreamReader(stream);
        string source = reader.ReadToEnd();

        // Invoke the D3DCompiler (FXC) to translate HLSL source text into binary GPU bytecode.
        ReadOnlyMemory<byte> bytecode = Compiler.Compile(source, entryPoint, shaderFileName, profile);
        return bytecode.ToArray();
    }
}

