namespace Tacos.Tests;

public class GeneratorSnapshotTests
{
    [Test]
    public async Task GeneratedPublicApiMatchesGoldenContract()
    {
        const string source = """
            using Tacos;
            namespace GeneratorSnapshot;

            [Input]
            public readonly record struct SourceFileData(string Path, string Text);

            [Interned]
            public readonly record struct WordData(string Text);

            [Tracked]
            public readonly record struct NodeData([property: Identity] string Key, string Text);

            [TacosInput(typeof(SourceFileData))]
            [TacosIntern(typeof(WordData))]
            [TacosTracked(typeof(NodeData))]
            public sealed partial class Database : TacosDatabase
            {
                [Tracked]
                public partial int Double(int key);
                private int DoubleCore(int key) => key * 2;

                [Tracked]
                public partial int Length(InputId<SourceFileData> source);
                private int LengthCore(InputId<SourceFileData> source) => GetSourceFileText(source).Length;
            }
            """;
        var result = GeneratorDiagnosticTests.RunGenerator(source);
        var generated = result.Results.Single().GeneratedSources.Single().SourceText.ToString();
        var snapshotPath = Path.Combine(
            AppContext.BaseDirectory,
            "GeneratorSnapshots",
            "PublicApi.txt"
        );
        var fragments = File.ReadAllLines(snapshotPath)
            .Where(line => line.Length != 0 && !line.StartsWith('#'));

        foreach (var fragment in fragments)
        {
            await Assert.That(generated).Contains(fragment);
        }
        await Assert.That(result.Diagnostics).IsEmpty();
    }
}
