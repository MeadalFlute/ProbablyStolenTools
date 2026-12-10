using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;

// Compares two generated static layout tables and decides whether the delta can
// only be the compiler renumbering closures, or whether a type the snapshot can
// actually reach has changed shape and needs a human to look at it.
//
// The tables are plain assemblies: one FieldsNNNNN method per type, built from
// ldtoken <type> followed by ldstr <field name> for each instance field. Reading
// those two opcodes rebuilds the table without running anything.
internal static class Program
{
    private sealed class Table
    {
        public string Mvid = "";
        public int DeclaredTypes;
        public SortedDictionary<string, List<string>> Types = new(StringComparer.Ordinal);
        public int FieldCount => Types.Sum(t => t.Value.Count);
    }

    private sealed class Change
    {
        public string Type { get; set; }
        public List<string> AddedFields { get; set; } = new();
        public List<string> RemovedFields { get; set; } = new();
        public bool CompilerGenerated { get; set; }
    }

    // C# names every compiler-generated type with a leading "<": <>c,
    // <>c__DisplayClass12_0, <DownloadPreview>d__98, <PrivateImplementationDetails>.
    // "<" cannot start a real identifier, so the simple name is enough. Matching
    // "<>" instead would miss iterator and async state machines, whose angle
    // brackets are not adjacent.
    private static bool IsCompilerGenerated(string fullName)
    {
        int slash = fullName.LastIndexOf('/');
        string simple = slash >= 0 ? fullName.Substring(slash + 1) : fullName;
        return simple.StartsWith("<", StringComparison.Ordinal);
    }

    private static Table Load(string path)
    {
        var table = new Table();
        var module = ModuleDefinition.ReadModule(path);
        var holder = module.Types.FirstOrDefault(t => t.Name == "SnapshotLayouts")
            ?? throw new InvalidOperationException("SnapshotLayouts holder not found in " + path);

        foreach (var method in holder.Methods.Where(m => m.Name.StartsWith("Fields", StringComparison.Ordinal)))
        {
            if (!method.HasBody) continue;
            string current = null;
            foreach (var instruction in method.Body.Instructions)
            {
                if (instruction.OpCode == OpCodes.Ldtoken && instruction.Operand is TypeReference reference)
                {
                    current = reference is GenericInstanceType instance
                        ? instance.ElementType.FullName
                        : reference.FullName;
                    if (!table.Types.ContainsKey(current)) table.Types[current] = new List<string>();
                }
                else if (instruction.OpCode == OpCodes.Ldstr && current != null)
                {
                    table.Types[current].Add((string)instruction.Operand);
                }
            }
        }

        var versions = holder.Methods.FirstOrDefault(m => m.Name == "ExpectedModules");
        if (versions != null && versions.HasBody)
        {
            var strings = versions.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldstr)
                .Select(i => (string)i.Operand).ToArray();
            for (int i = 0; i + 1 < strings.Length; i += 2)
                if (strings[i] == "Assembly-CSharp.dll") table.Mvid = strings[i + 1];
        }

        var known = holder.Methods.FirstOrDefault(m => m.Name == "KnownTypes");
        if (known != null && known.HasBody)
            table.DeclaredTypes = known.Body.Instructions.Count(i => i.OpCode == OpCodes.Ldtoken);
        return table;
    }

    private static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("usage: LayoutDiff <old.dll> <new.dll> [--json <output.json>]");
            return 2;
        }

        string jsonPath = null;
        for (int i = 2; i + 1 < args.Length; i++)
            if (args[i] == "--json") jsonPath = args[i + 1];

        var before = Load(args[0]);
        var after = Load(args[1]);

        var added = after.Types.Keys.Except(before.Types.Keys, StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var removed = before.Types.Keys.Except(after.Types.Keys, StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToList();

        var changes = new List<Change>();
        foreach (var pair in after.Types)
        {
            if (!before.Types.TryGetValue(pair.Key, out var previous)) continue;
            var plus = pair.Value.Except(previous, StringComparer.Ordinal).ToList();
            var minus = previous.Except(pair.Value, StringComparer.Ordinal).ToList();
            if (plus.Count == 0 && minus.Count == 0) continue;
            changes.Add(new Change
            {
                Type = pair.Key,
                AddedFields = plus,
                RemovedFields = minus,
                CompilerGenerated = IsCompilerGenerated(pair.Key)
            });
        }

        var business = changes.Where(c => !c.CompilerGenerated).OrderBy(c => c.Type, StringComparer.Ordinal).ToList();
        var businessAdded = added.Where(n => !IsCompilerGenerated(n)).ToList();
        var businessRemoved = removed.Where(n => !IsCompilerGenerated(n)).ToList();

        bool inert = business.Count == 0 && businessAdded.Count == 0 && businessRemoved.Count == 0;
        string reason = inert
            ? "Only compiler-generated closures changed; no type the snapshot can reach altered shape."
            : "A non-compiler type changed shape; confirm the new fields belong in the snapshot before shipping.";

        Console.WriteLine($"old mvid={before.Mvid} types={before.DeclaredTypes} fields={before.FieldCount}");
        Console.WriteLine($"new mvid={after.Mvid} types={after.DeclaredTypes} fields={after.FieldCount}");
        Console.WriteLine($"added={added.Count} removed={removed.Count} changed={changes.Count}");
        Console.WriteLine($"business-added={businessAdded.Count} business-removed={businessRemoved.Count} business-changed={business.Count}");
        foreach (var name in businessAdded) Console.WriteLine($"  + type {name} [{string.Join(", ", after.Types[name])}]");
        foreach (var name in businessRemoved) Console.WriteLine($"  - type {name}");
        foreach (var change in business)
        {
            Console.WriteLine($"  ~ type {change.Type}");
            if (change.AddedFields.Count > 0) Console.WriteLine($"      + {string.Join(", ", change.AddedFields)}");
            if (change.RemovedFields.Count > 0) Console.WriteLine($"      - {string.Join(", ", change.RemovedFields)}");
        }
        Console.WriteLine($"verdict={(inert ? "Inert" : "Review")}");

        if (jsonPath != null)
        {
            var payload = new
            {
                Old = new { Path = Path.GetFullPath(args[0]), Mvid = before.Mvid, Types = before.DeclaredTypes, Fields = before.FieldCount },
                New = new { Path = Path.GetFullPath(args[1]), Mvid = after.Mvid, Types = after.DeclaredTypes, Fields = after.FieldCount },
                AddedTypes = added,
                RemovedTypes = removed,
                ChangedTypes = changes.Select(c => new { c.Type, c.AddedFields, c.RemovedFields, c.CompilerGenerated }),
                BusinessChanges = new
                {
                    Added = businessAdded,
                    Removed = businessRemoved,
                    Changed = business.Select(c => new { c.Type, c.AddedFields, c.RemovedFields })
                },
                Verdict = inert ? "Inert" : "Review",
                Reason = reason
            };
            var options = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
            File.WriteAllText(jsonPath, JsonSerializer.Serialize(payload, options), new UTF8Encoding(false));
            Console.WriteLine($"json={Path.GetFullPath(jsonPath)}");
        }
        return 0;
    }
}
