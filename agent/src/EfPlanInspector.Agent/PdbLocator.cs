using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;

namespace EfPlanInspector.Agent;

/// <summary>
/// Reads portable PDBs when the runtime gives no file for a frame. .NET 8 reports IL offset 0 for async
/// frames in generic types, so StackFrame has no file or line for them. The PDB still names the file, and
/// the method's first statement gives an approximate line.
/// </summary>
internal sealed class PdbLocator
{
    private readonly ConcurrentDictionary<Module, MetadataReaderProvider?> _providers = new();
    private readonly string _runtimeDirectory = RuntimeEnvironment.GetRuntimeDirectory();

    public sealed record Location(string File, int Line, int Column, bool Approximate);

    public Location? Find(MethodBase method, int ilOffset)
    {
        var provider = _providers.GetOrAdd(method.Module, Open);
        if (provider is null)
            return null;

        var reader = provider.GetMetadataReader();
        var handle = MetadataTokens.MethodDefinitionHandle(method.MetadataToken);
        var info = reader.GetMethodDebugInformation(handle.ToDebugInformationHandle());
        SequencePoint? exact = null;
        SequencePoint? first = null;
        foreach (var point in info.GetSequencePoints())
        {
            if (point.IsHidden)
                continue;
            // The opening brace has a one-character sequence point; the first statement is what we want.
            var isBrace = point.StartLine == point.EndLine && point.EndColumn - point.StartColumn == 1;
            if (!isBrace)
                first ??= point;
            if (ilOffset > 0 && point.Offset <= ilOffset)
                exact = point;
        }
        var chosen = exact ?? first;
        if (chosen is null)
            return null;
        var document = reader.GetDocument(chosen.Value.Document);
        return new Location(reader.GetString(document.Name), chosen.Value.StartLine, chosen.Value.StartColumn, exact is null);
    }

    private MetadataReaderProvider? Open(Module module)
    {
        try
        {
            var path = module.Assembly.Location;
            if (string.IsNullOrEmpty(path) || path.StartsWith(_runtimeDirectory, StringComparison.Ordinal))
                return null;

            var pdb = Path.ChangeExtension(path, ".pdb");
            if (File.Exists(pdb))
                return MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(pdb));

            using var pe = new PEReader(File.OpenRead(path));
            foreach (var entry in pe.ReadDebugDirectory())
            {
                if (entry.Type == DebugDirectoryEntryType.EmbeddedPortablePdb)
                    return pe.ReadEmbeddedPortablePdbDebugDirectoryData(entry);
            }
            return null;
        }
        catch
        {
            // Windows PDBs, missing files and unreadable streams all mean: no location.
            return null;
        }
    }
}
