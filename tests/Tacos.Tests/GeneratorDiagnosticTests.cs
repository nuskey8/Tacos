using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Tacos.SourceGenerator;

namespace Tacos.Tests;

public class GeneratorDiagnosticTests
{
    [Test]
    [Arguments(
        "public sealed class TestDatabase : TacosDatabase { [Tracked] public partial int Value(int key); }",
        "TACOS001"
    )]
    [Arguments(
        "public sealed partial class TestDatabase<T> : TacosDatabase { [Tracked] public partial int Value(int key); }",
        "TACOS003"
    )]
    [Arguments(
        "public sealed partial class TestDatabase : TacosDatabase { [Tracked] public static partial int Value(int key); }",
        "TACOS004"
    )]
    [Arguments(
        "public sealed partial class TestDatabase : TacosDatabase { [Tracked] public partial int Value(int key); }",
        "TACOS005"
    )]
    [Arguments(
        "public sealed partial class TestDatabase : TacosDatabase { [Tracked] public partial int Value(int key); [Tracked] public partial int Value(string key); }",
        "TACOS006"
    )]
    [Arguments(
        "public sealed class BadComparer { } public sealed partial class TestDatabase : TacosDatabase { [Tracked, TacosKeyComparer(typeof(BadComparer))] public partial int Value(int key); private int ValueCore(int key) => key; }",
        "TACOS007"
    )]
    [Arguments(
        "public sealed partial class TestDatabase : TacosDatabase { [Tracked(CycleFallback = \"Missing\")] public partial int Value(int key); private int ValueCore(int key) => key; }",
        "TACOS008"
    )]
    [Arguments(
        "public sealed partial class TestDatabase : TacosDatabase { [Tracked] public partial int Value(int key); private int ValueCore(int key) => key; public void ClearCaches() { } }",
        "TACOS011"
    )]
    [Arguments(
        "[Input] public readonly record struct FileData(string Text); public sealed partial class TestDatabase : TacosDatabase { [Tracked] public partial int Length(InputId<FileData> file); private int LengthCore(InputId<FileData> file) => 0; }",
        "TACOS013"
    )]
    [Arguments(
        "public sealed partial class TestDatabase : TacosDatabase { [Tracked] public partial int Value(int key); private int ValueCore(int key, int notCancellationToken) => key; }",
        "TACOS005"
    )]
    public async Task InvalidDeclarationsReportExpectedDiagnostic(
        string declaration,
        string diagnosticId
    )
    {
        var diagnostics = RunGenerator("using Tacos; " + declaration).Diagnostics;

        await Assert.That(diagnostics.Select(diagnostic => diagnostic.Id)).Contains(diagnosticId);
    }

    internal static GeneratorDriverRunResult RunGenerator(string source)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(source);
        var references = AppDomain
            .CurrentDomain.GetAssemblies()
            .Where(assembly => !assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
            .Select(assembly => MetadataReference.CreateFromFile(assembly.Location));
        var compilation = CSharpCompilation.Create(
            "GeneratorTest",
            [syntaxTree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TacosGenerator());

        return driver.RunGenerators(compilation).GetRunResult();
    }

    [Test]
    public async Task RegisteredTypesSupportRequiredInitProperties()
    {
        const string source = """
            using Tacos;

            [Interned]
            public sealed class SymbolData
            {
                public required string Name { get; init; }
                public required int Arity { get; init; }
            }

            [Tracked]
            public sealed class ItemData
            {
                [Identity]
                public required string Key { get; init; }
                public required string Value { get; init; }
            }

            [TacosIntern(typeof(SymbolData))]
            [TacosTracked(typeof(ItemData))]
            public sealed partial class TestDatabase : TacosDatabase;
            """;
        var syntaxTree = CSharpSyntaxTree.ParseText(source);
        var references = AppDomain
            .CurrentDomain.GetAssemblies()
            .Where(assembly => !assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
            .Select(assembly => MetadataReference.CreateFromFile(assembly.Location));
        var compilation = CSharpCompilation.Create(
            "RequiredInitGeneratorTest",
            [syntaxTree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TacosGenerator());

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics).IsEmpty();
        await Assert
            .That(
                output
                    .GetDiagnostics()
                    .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            )
            .IsEmpty();
    }
}
