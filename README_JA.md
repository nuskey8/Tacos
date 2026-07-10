# Tacos
An on-demand, incremental computation framework for .NET, heavily inspired by salsa.

[![NuGet](https://img.shields.io/nuget/v/Tacos.svg)](https://www.nuget.org/packages/Tacos)
[![Releases](https://img.shields.io/github/release/nuskey8/Tacos.svg)](https://github.com/nuskey8/Tacos/releases)
[![license](https://img.shields.io/badge/LICENSE-MIT-green.svg)](LICENSE)

[English](./README.md) | 日本語

## 概要

Tacosは.NET向けのオンデマンド、インクリメンタル計算のためのフレームワークです。コンセプトやAPIは[salsa](https://github.com/salsa-rs/salsa)に強くインスパイアされており、Source Generatorを活用したハイパフォーマンスな増分計算の機能を提供します。

## インストール

Tacosを利用するには.NET 10以上が必要です。NuGet経由でのインストールが可能です。

```bash
dotnet add Tacos
```

## 使い方

### Input

Tacosにおける全ての入力は`[Input]`属性を追加した構造体で表現されます。これは`readonly record struct`として定義することが推奨されます。

```cs
using Tacos;

// 入力ファイルを表す構造体
[Input]
public readonly record struct SourceFileData(string Path, string Text);
```

### データベース

Tacosでは全ての入力に対する出力はキャッシュされ、単一のインメモリデータベースに格納されます。これは`TacosDatabase`を継承した`partial class`として定義します。

```cs
public sealed partial class ExampleDatabase : TacosDatabase { }
```

これに先ほど定義したInput型を登録します。

```cs
[TacosInput(typeof(SourceFileData))]
public sealed partial class ExampleDatabase : TacosDatabase { }
```

これによりSource Generatorが対応するメソッドを生成します。

```cs
var db = new ExampleDatabase();

var source = """
Console.WriteLine("Hello!");
Console.WriteLine("How are you?");
Console.WriteLine("Goodbye!");
"""

InputId<SourceFile> file = db.CreateSourceFile("Program.cs", source);
string text = db.GetSourceFileText(file);
db.SetSourceFileText(file, newText);
```

Input構造体はデータベース内部では型付けされた整数値のID(`InputId<T>`)で表現されます。

### Trackedメソッド

続いてTrackedメソッドを定義します。これはデータベース内で定義されるメソッドで、Tacosによって追跡され、結果は自動的にメモ化されます。

Trackedメソッドは以下のように定義されます。

```cs
public sealed partial class ExampleDatabase : TacosDatabase
{
    [Tracked]
    public partial int LineCount(InputId<SourceFileData> file);

    int LineCountCore(InputId<SourceFileData> file)
    {
        return GetSourceFileText(file).Split('\n').Length;
    }
}
```

外部APIとしてのメソッドは`[Tracked]`属性でマークされ、`partial`で定義のみを記述します。また、入力には先ほど定義したInput構造体を型引数に持つ`InputId<T>`を指定します。

```cs
[Tracked]
public partial int LineCount(InputId<SourceFileData> file);
```

実際の実装は`MethodName + Core`という名前のメソッドに記述します。

```cs
int LineCountCore(InputId<SourceFileData> file)
{
    return GetSourceFileText(file).Split('\n').Length;
}
```

実装のメソッドの名前は`[Tracked(Implementation = nameof(ComputeLineCount)]`のように指定することも可能です。

これは以下のように利用できます。

```cs
var db = new ExampleDatabase();

var source = """
Console.WriteLine("Hello!");
Console.WriteLine("How are you?");
Console.WriteLine("Goodbye!");
"""

var file = db.CreateSourceFile("Program.cs", source);

_ = db.LineCount(file); // 計算が実行される
_ = db.LineCount(file); // メモ化され、再計算は行われない
```

### 　値の更新

生成されたsetterメソッドを用いて内部の値を更新できます。値が変更された場合、その入力に依存するTrackedメソッドは再計算されます。

```csharp
db.SetSourceFileText(file, newText);
```

複数の変更を同時に公開したい場合は生成されるUpdateを利用できます。

```csharp
using (var update = db.BeginUpdate())
{
    update.SetSourceFileText(fileA, textA);
    update.SetSourceFileText(fileB, textB);
    update.Commit();
}
```

## Snapshot

読み取り用のSnapshotを作成することも可能です。

```csharp
using var snapshot = db.CreateSnapshot();

var tree = snapshot.Parse("Program.cs");
var diagnostics = snapshot.Check("Program.cs");
Console.WriteLine(snapshot.Revision);
```

これは別スレッドに渡すことも可能です。

```csharp
var snapshot = db.CreateSnapshot();
var diagnostics = await Task.Run(() =>
{
    using (snapshot)
    {
        return snapshot.Check(file);
    }
});
```

新しい書き込みが要求されると、古いSnapshot上で実行中のqueryは`OperationCanceledException`で中断
されます。その場合は古いSnapshotを`Dispose()`し、必要なら新しくSnapshotを作成して処理を再試行してください。

> [!WARNING]
> Snapshotを保持したスレッドから同期的にInputを更新しないでください。これはSnapshotの完了を待機するため、デッドロックが発生する可能性があります。


## Accumulator

クエリの結果とは別に、診断などを情報をAccumulatorとして保持することができます。

```csharp
public sealed record Diagnostic(string Code, string Message);

[Tracked]
public partial SyntaxTree Parse(InputId<SourceFileData> file);

private SyntaxTree ParseCore(InputId<SourceFileData> file)
{
    var tree = Parser.Parse(GetSourceFileText(file));
    foreach (var error in tree.Errors)
    {
        Accumulate(new Diagnostic("PARSE001", error.Message));
    }

    return tree;
}
```

Trackedメソッドごとに`XxxWithAccumulations`が生成されるため、これを用いて取得が可能です。

```csharp
var result = db.ParseWithAccumulations("Program.cs");

SyntaxTree tree = result.Value;
IEnumerable<Diagnostic> diagnostics = result.GetAccumulated<Diagnostic>();
```

## Interned

識別子やパスなどの同じ値が大量に現れる型は`[Interned]`で内部のインターンプールに登録し、IDとして管理することが可能になります。

```csharp
[Interned]
public readonly record struct Identifier(string Text);

[TacosIntern(typeof(Identifier))]
public sealed partial class ExampleDatabase : TacosDatabase;
```

これにより次のAPIが生成されます。

```csharp
 InternId<Identifier> first = db.InternIdentifier("System");
 InternId<Identifier> same = db.InternIdentifier("System");

Debug.Assert(first == same);
Debug.Assert(db.GetIdentifierText(first) == "System");
```

## Tracked Entity

構造体を`[Tracked]`でマークすることにより、編集前後で同じSymbolや構文のノードなどに安定したIDを与えることができます。

```csharp
[Tracked]
public readonly record struct Symbol(
    [property: Identity] InternId<Identifier> Name,
    SyntaxNode Syntax,
    TypeSymbol Type
);

[TacosTracked(typeof(Symbol))]
public sealed partial class ExampleDatabase : TacosDatabase;
```

これに対し、Source Generatorはそれぞれのプロパティへのgetterメソッドを生成します。

```csharp
InternId<Identifier> name = db.GetSymbolName(id);
TypeSymbol type = db.GetSymbolType(id);

bool exists = db.TryResolveSymbol(id, out Symbol? wholeValue);
```

これはクエリ内部で以下のようにして生成できます。

```csharp
[Tracked]
public partial TrackedId<SymbolData>[] ParseSymbols(InputId<SourceFile> file);

TrackedId<SymbolData>[] ParseSymbolsCore(InputId<SourceFile> file)
{
    return Parser.Parse(GetSourceFileText(file))
        .Select(symbol => CreateSymbol(
            InternIdentifier(symbol.Name),
            symbol.Syntax,
            TypeSymbol.Unknown))
        .ToArray();
}
```

## カスタムEqualityComparer

`[TacosKeyComparer]`または`[TacosComparer]`を用いて、キーやクエリ結果の同値判定に用いる`IEqualityComparer<T>`を差し替えることが可能です。

```csharp
public sealed class IgnoreCaseComparer : IEqualityComparer<string>
{
    public bool Equals(string? x, string? y)
        => StringComparer.OrdinalIgnoreCase.Equals(x, y);

    public int GetHashCode(string value)
        => StringComparer.OrdinalIgnoreCase.GetHashCode(value);
}

[Input]
public readonly record struct ProjectData(
    string Name,
    [property: TacosComparer(typeof(IgnoreCaseComparer))] string Label
);
```

## クエリのキャンセル

InputやEntityへの書き込みが開始されると実行中の計算は自動的にキャンセルされます。明示的にキャンセルを要求する場合は`RequestCancellation()`を呼び出します。

```csharp
db.RequestCancellation();
```

キャンセルは`OperationCanceledException`として通知されます。

また、クエリ内で`CancellationToken`を受け取ることも可能です。

```csharp
[Tracked]
public partial AnalysisResult Analyze(string path);

private AnalysisResult AnalyzeCore(string path, CancellationToken cancellationToken)
{
    var tree = Parse(path);
    foreach (var node in tree.Nodes)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // なんらかの処理
    }

    return Analyzer.Analyze(tree);
}
```

## 循環参照

デフォルトでは計算中に循環依存が発生した場合に`TacosCycleException`がスローされます。

```text
ResolveType(A) -> ResolveType(B) -> ResolveType(A)
```

循環時の回復処理を行うには`CycleFallback`を指定します。

```csharp
[Tracked(CycleFallback = nameof(UnknownType))]
public partial TypeSymbol ResolveType(SymbolId symbol);

TypeSymbol UnknownType(SymbolId symbol)
{
    return TypeSymbol.Unknown;
}
```

また、`CycleMaxIterations`を指定することで、値が一致するまで処理を反復させることができます。

```csharp
[Tracked(CycleFallback = nameof(UnknownType), CycleMaxIterations = 16)]
public partial TypeSymbol ResolveType(SymbolId symbol);
```

上限までに収束しなければ`TacosException`がスローされます。

## キャッシュ管理

明示的にキャッシュを管理するためのAPIがいくつか提供されています。

```csharp
db.ClearCaches(); // 全てのキャッシュを削除
db.ClearQueryCache("Parse"); // 指定されたクエリのキャッシュを削除
int removed = db.TrimCaches(20); // 20 revisionより長く未使用のエントリーを削除

// キャッシュの統計を取得
TacosCacheStatistics stats = db.GetCacheStatistics();
Console.WriteLine(stats.TotalEntryCount);
```

## イベント処理

`ITacosObserver`を用いてデータベースのイベントを購読することが可能です。

```cs
public sealed class QueryObserver : ITacosObserver
{
    public void OnWillExecute(in TacosWillExecuteEventArgs args)
    {
        Console.WriteLine($"{args.Revision}: {args.QueryName} {args.ExecutionReason}");
    }

    public void OnValueChanged(in TacosValueChangedEventArgs args)
    {
        Console.WriteLine($"{args.Revision}: changed {args.QueryName}");
    }
}

IDisposable subscription = db.SubscribeEvents(new QueryObserver());
```

## ライセンス

このライブラリは[MIT License](LICENSE)の下で公開されています。
