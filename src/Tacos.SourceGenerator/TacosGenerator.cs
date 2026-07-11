using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Tacos.SourceGenerator;

[Generator(LanguageNames.CSharp)]
public sealed class TacosGenerator : IIncrementalGenerator
{
    const string InputAttributeName = "Tacos.InputAttribute";
    const string TrackedAttributeName = "Tacos.TrackedAttribute";
    const string InternedAttributeName = "Tacos.InternedAttribute";
    const string TacosInputAttributeName = "Tacos.TacosInputAttribute";
    const string TacosInternAttributeName = "Tacos.TacosInternAttribute";
    const string TacosTrackedAttributeName = "Tacos.TacosTrackedAttribute";
    const string IdentityAttributeName = "Tacos.IdentityAttribute";
    const string ComparerAttributeName = "Tacos.TacosComparerAttribute";
    const string KeyComparerAttributeName = "Tacos.TacosKeyComparerAttribute";

    static readonly DiagnosticDescriptor DatabaseMustBePartial = CreateDiagnostic(
        "TACOS001",
        "Database must be partial",
        "Tacos database '{0}' must be declared partial"
    );
    static readonly DiagnosticDescriptor UnsupportedDatabase = CreateDiagnostic(
        "TACOS003",
        "Database shape is not supported",
        "Tacos database '{0}' must be a non-generic top-level class"
    );
    static readonly DiagnosticDescriptor InvalidQuery = CreateDiagnostic(
        "TACOS004",
        "Invalid query declaration",
        "Query '{0}' must be a non-static, non-generic partial method with non-ref parameters and a non-void return type"
    );
    static readonly DiagnosticDescriptor MissingImplementation = CreateDiagnostic(
        "TACOS005",
        "Tracked implementation was not found",
        "Tracked query '{0}' requires a method named '{1}' with the same parameters, an optional trailing CancellationToken, and the same return type"
    );
    static readonly DiagnosticDescriptor DuplicateQueryName = CreateDiagnostic(
        "TACOS006",
        "Query overloads are not supported",
        "Query name '{0}' is used more than once in database '{1}'"
    );
    static readonly DiagnosticDescriptor InvalidComparer = CreateDiagnostic(
        "TACOS007",
        "Comparer is not valid",
        "Comparer '{0}' on query '{1}' must be constructible and implement the required IEqualityComparer<T> interface; custom key comparers currently require exactly one query parameter"
    );
    static readonly DiagnosticDescriptor MissingCycleFallback = CreateDiagnostic(
        "TACOS008",
        "Cycle fallback was not found",
        "Tracked query '{0}' specifies cycle fallback '{1}', but no method with the same parameters, an optional trailing CancellationToken, and the same return type was found"
    );
    static readonly DiagnosticDescriptor InvalidInterned = CreateDiagnostic(
        "TACOS009",
        "Invalid interned declaration",
        "Interned method '{0}' must have exactly one non-ref parameter TValue and return InternId<TValue>"
    );
    static readonly DiagnosticDescriptor InvalidTrackedEntity = CreateDiagnostic(
        "TACOS010",
        "Invalid tracked entity declaration",
        "Tracked entity method '{0}' must have key and value parameters and return TrackedId<TValue>"
    );
    static readonly DiagnosticDescriptor GeneratedMemberConflict = CreateDiagnostic(
        "TACOS011",
        "Generated member name conflicts with an existing member",
        "Query '{0}' would generate member '{1}', which already exists in database '{2}'"
    );
    static readonly DiagnosticDescriptor InvalidTacosType = CreateDiagnostic(
        "TACOS012",
        "Invalid Tacos type registration",
        "Registered Tacos type '{0}' must have the matching type attribute and at least one public readable property"
    );
    static readonly DiagnosticDescriptor UnregisteredIdType = CreateDiagnostic(
        "TACOS013",
        "ID schema is not registered",
        "{0} type '{1}' used by query '{2}' is not registered in database '{3}'; add [{4}(typeof({1}))]"
    );

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var databases = context
            .SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax { BaseList: not null },
                static (syntaxContext, _) =>
                    syntaxContext.SemanticModel.GetDeclaredSymbol(
                        (ClassDeclarationSyntax)syntaxContext.Node
                    ) as INamedTypeSymbol
            )
            .Where(static type => type is not null && DerivesFromTacosDatabase(type))
            .Select(static (type, _) => type!);
        context.RegisterSourceOutput(
            databases.Collect(),
            static (productionContext, databaseSymbols) =>
            {
                foreach (
                    var database in databaseSymbols
                        .GroupBy(GetMetadataName, StringComparer.Ordinal)
                        .Select(group => group.First())
                        .OrderBy(GetMetadataName, StringComparer.Ordinal)
                )
                {
                    Generate(productionContext, database);
                }
            }
        );
    }

    static void Generate(SourceProductionContext context, INamedTypeSymbol database)
    {
        var location = database.Locations.FirstOrDefault();
        if (
            database.DeclaringSyntaxReferences.All(reference =>
                reference.GetSyntax() is not ClassDeclarationSyntax declaration
                || !declaration.Modifiers.Any(modifier => modifier.ValueText == "partial")
            )
        )
        {
            context.ReportDiagnostic(
                Diagnostic.Create(DatabaseMustBePartial, location, database.Name)
            );
            return;
        }

        if (database.ContainingType is not null || database.TypeParameters.Length != 0)
        {
            context.ReportDiagnostic(
                Diagnostic.Create(UnsupportedDatabase, location, database.Name)
            );
            return;
        }

        var methods = database
            .GetMembers()
            .OfType<IMethodSymbol>()
            .Where(method => GetQueryKind(method) is not QueryKind.None)
            .ToImmutableArray();
        var duplicateNames = methods
            .GroupBy(method => method.Name)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToImmutableHashSet();
        foreach (var name in duplicateNames)
        {
            context.ReportDiagnostic(
                Diagnostic.Create(DuplicateQueryName, location, name, database.Name)
            );
        }

        var generatedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (
            var name in new[]
            {
                "BeginUpdate",
                "Update",
                "CreateSnapshot",
                "Snapshot",
                "ClearCaches",
                "ClearQueryCache",
                "TrimCaches",
                "GetCacheStatistics",
            }
        )
        {
            if (
                database.GetMembers(name).Length == 0
                || name is "Update" or "Snapshot"
                    && database.GetMembers(name).OfType<INamedTypeSymbol>().Any()
            )
            {
                generatedNames.Add(name);
                continue;
            }

            context.ReportDiagnostic(
                Diagnostic.Create(
                    GeneratedMemberConflict,
                    location,
                    database.Name,
                    name,
                    database.Name
                )
            );
            return;
        }

        var queries = ImmutableArray.CreateBuilder<QueryModel>();
        foreach (var method in methods)
        {
            if (duplicateNames.Contains(method.Name))
            {
                continue;
            }

            if (!IsValidQuery(method))
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        InvalidQuery,
                        method.Locations.FirstOrDefault(),
                        method.ToDisplayString()
                    )
                );
                continue;
            }

            var kind = GetQueryKind(method);
            if (kind is QueryKind.Interned && !IsValidInterned(method))
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        InvalidInterned,
                        method.Locations.FirstOrDefault(),
                        method.Name
                    )
                );
                continue;
            }
            if (kind is QueryKind.Entity or QueryKind.InputEntity && !IsValidEntity(method))
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        InvalidTrackedEntity,
                        method.Locations.FirstOrDefault(),
                        method.Name
                    )
                );
                continue;
            }

            if (kind is QueryKind.Interned or QueryKind.Entity or QueryKind.InputEntity)
            {
                var primitiveKeyComparer = GetComparer(method, KeyComparerAttributeName);
                var primitiveValueComparer = GetComparer(method, ComparerAttributeName);
                var keyTarget = method.Parameters[0].Type;
                var valueTarget = kind is QueryKind.Entity or QueryKind.InputEntity
                    ? method.Parameters[1].Type
                    : method.Parameters[0].Type;
                if (
                    !ValidateComparer(context, method, primitiveKeyComparer, keyTarget)
                    || !ValidateComparer(context, method, primitiveValueComparer, valueTarget)
                )
                {
                    continue;
                }

                if (!ReserveGeneratedNames(context, database, method, kind, generatedNames))
                {
                    continue;
                }

                queries.Add(
                    new QueryModel(
                        method,
                        kind,
                        null,
                        null,
                        0,
                        false,
                        false,
                        primitiveKeyComparer,
                        primitiveValueComparer
                    )
                );
                continue;
            }
            var implementationName =
                kind is QueryKind.Tracked ? GetImplementationName(method) : null;
            var cycleFallbackName = kind is QueryKind.Tracked ? GetCycleFallbackName(method) : null;
            var cycleMaxIterations = kind is QueryKind.Tracked ? GetCycleMaxIterations(method) : 0;
            var implementationAcceptsCancellation = false;
            var cycleFallbackAcceptsCancellation = false;
            if (cycleMaxIterations > 0 && cycleFallbackName is null)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        MissingCycleFallback,
                        method.Locations.FirstOrDefault(),
                        method.Name,
                        "CycleFallback"
                    )
                );
                continue;
            }
            if (
                implementationName is not null
                && !HasImplementation(
                    database,
                    method,
                    implementationName,
                    out implementationAcceptsCancellation
                )
            )
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        MissingImplementation,
                        method.Locations.FirstOrDefault(),
                        method.Name,
                        implementationName
                    )
                );
                continue;
            }
            if (
                cycleFallbackName is not null
                && !HasImplementation(
                    database,
                    method,
                    cycleFallbackName,
                    out cycleFallbackAcceptsCancellation
                )
            )
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        MissingCycleFallback,
                        method.Locations.FirstOrDefault(),
                        method.Name,
                        cycleFallbackName
                    )
                );
                continue;
            }

            var valueComparer = GetComparer(method, ComparerAttributeName);
            var keyComparer = GetComparer(method, KeyComparerAttributeName);
            if (
                !ValidateComparer(context, method, valueComparer, method.ReturnType)
                || !ValidateKeyComparer(context, method, keyComparer)
            )
            {
                continue;
            }

            if (!ReserveGeneratedNames(context, database, method, kind, generatedNames))
            {
                continue;
            }

            queries.Add(
                new QueryModel(
                    method,
                    kind,
                    implementationName,
                    cycleFallbackName,
                    cycleMaxIterations,
                    implementationAcceptsCancellation,
                    cycleFallbackAcceptsCancellation,
                    keyComparer,
                    valueComparer
                )
            );
        }

        if (queries.Count == 0)
        {
            return;
        }

        var tacosTypes = GetRegisteredTypes(context, database);
        if (!ValidateRegisteredIds(context, database, queries, tacosTypes))
        {
            return;
        }
        context.AddSource(
            $"{GetMetadataName(database)}.Tacos.g.cs",
            SourceText.From(Render(database, queries.ToImmutable(), tacosTypes), Encoding.UTF8)
        );
    }

    static string Render(
        INamedTypeSymbol database,
        ImmutableArray<QueryModel> queries,
        ImmutableArray<TacosTypeModel> tacosTypes
    )
    {
        var namespaceName = database.ContainingNamespace.IsGlobalNamespace
            ? null
            : database.ContainingNamespace.ToDisplayString();
        var databaseType = TypeName(database);
        var builder = new CodeBuilder();
        builder.AppendLine("// <auto-generated/>", false);
        builder.AppendLine("#nullable enable", false);
        builder.AppendLine();
        if (namespaceName is not null)
        {
            builder.AppendLine($"namespace {namespaceName};", false);
            builder.AppendLine();
        }

        using (builder.BeginBlockScope($"partial class {database.Name}"))
        {
            foreach (
                var query in queries.Where(query =>
                    query.Kind is QueryKind.Input or QueryKind.Tracked
                    && query.Method.Parameters.Length > 1
                )
            )
            {
                RenderKey(builder, query);
            }

            foreach (
                var query in queries.Where(query =>
                    query.Kind is QueryKind.Input or QueryKind.Tracked
                )
            )
            {
                RenderQuery(builder, databaseType, query);
            }

            foreach (var query in queries.Where(query => query.Kind is QueryKind.Interned))
            {
                RenderInterned(builder, query);
            }

            foreach (
                var query in queries.Where(query =>
                    query.Kind is QueryKind.Entity or QueryKind.InputEntity
                )
            )
            {
                RenderEntity(builder, query);
            }

            foreach (var type in tacosTypes)
            {
                RenderTacosType(builder, type);
            }

            RenderUpdate(builder, databaseType, queries, tacosTypes);
            RenderSnapshot(builder, databaseType, queries, tacosTypes);
            RenderCacheMaintenance(builder, queries);
        }

        return builder.ToString();
    }

    static void RenderKey(CodeBuilder builder, QueryModel query)
    {
        var method = query.Method;
        var keyType = KeyType(method);
        using (
            builder.BeginBlockScope(
                $"readonly struct {keyType} : global::System.IEquatable<{keyType}>"
            )
        )
        {
            for (var index = 0; index < method.Parameters.Length; index++)
            {
                builder.AppendLine(
                    $"internal readonly {TypeName(method.Parameters[index].Type)} Item{index};"
                );
            }

            builder.AppendLine();
            using (builder.BeginBlockScope($"internal {keyType}({ParameterList(method)})"))
            {
                for (var index = 0; index < method.Parameters.Length; index++)
                {
                    builder.AppendLine($"Item{index} = {ParameterName(method.Parameters[index])};");
                }
            }

            var equality = string.Join(
                " && ",
                method.Parameters.Select(
                    (parameter, index) =>
                        $"global::System.Collections.Generic.EqualityComparer<{TypeName(parameter.Type)}>.Default.Equals(Item{index}, other.Item{index})"
                )
            );
            builder.AppendLine();
            builder.AppendLine($"public bool Equals({keyType} other) => {equality};");
            builder.AppendLine(
                $"public override bool Equals(object? obj) => obj is {keyType} other && Equals(other);"
            );
            using (builder.BeginBlockScope("public override int GetHashCode()"))
            {
                builder.AppendLine("var hash = new global::System.HashCode();");
                for (var index = 0; index < method.Parameters.Length; index++)
                {
                    builder.AppendLine($"hash.Add(Item{index});");
                }
                builder.AppendLine("return hash.ToHashCode();");
            }

            var items = string.Join(
                ", ",
                Enumerable.Range(0, method.Parameters.Length).Select(index => $"{{Item{index}}}")
            );
            builder.AppendLine($"public override string ToString() => $\"({items})\";");
        }
        builder.AppendLine();
    }

    static void RenderQuery(CodeBuilder builder, string databaseType, QueryModel query)
    {
        var method = query.Method;
        var keyType = KeyType(method);
        var valueType = TypeName(method.ReturnType);
        var tableType =
            query.Kind is QueryKind.Input
                ? $"global::Tacos.InputTable<{keyType}, {valueType}>"
                : $"global::Tacos.QueryTable<{databaseType}, {keyType}, {valueType}>";
        var field = $"__tacos_{method.Name}";
        var sync = $"{field}_sync";
        var accessibility = AccessibilityText(method.DeclaredAccessibility);
        builder.AppendLine($"{tableType}? {field};");
        builder.AppendLine($"object? {sync};");
        builder.AppendLine();
        builder.AppendLine(
            $"{accessibility} partial {valueType} {method.Name}({ParameterList(method)})"
        );
        using (builder.BeginIndentScope())
        {
            builder.AppendLine($"=> Get_{method.Name}_Table().Get({KeyExpression(method)});");
        }
        builder.AppendLine();

        if (query.Kind is QueryKind.Input)
        {
            builder.AppendLine($"public void Set{method.Name}({AppendValueAndDurability(method)})");
            using (builder.BeginIndentScope())
            {
                builder.AppendLine(
                    $"=> Get_{method.Name}_Table().Set({KeyExpression(method)}, value, durability);"
                );
            }
        }
        else
        {
            builder.AppendLine(
                $"{accessibility} global::Tacos.TacosQueryResult<{valueType}> {method.Name}WithAccumulations({ParameterList(method)})"
            );
            using (builder.BeginIndentScope())
            {
                builder.AppendLine(
                    $"=> Get_{method.Name}_Table().GetWithAccumulations({KeyExpression(method)});"
                );
            }
        }
        builder.AppendLine();

        var keyComparer = ComparerExpression(query.KeyComparer);
        var valueComparer = ComparerExpression(query.ValueComparer);
        string factory;
        if (query.Kind is QueryKind.Input)
        {
            factory = $"new(Runtime, \"{method.Name}\", {keyComparer}, {valueComparer})";
        }
        else
        {
            var arguments = string.Join(
                ", ",
                Enumerable
                    .Range(0, method.Parameters.Length)
                    .Select(index => method.Parameters.Length == 1 ? "key" : $"key.Item{index}")
            );
            var implementationArguments = AppendCancellationToken(
                arguments,
                query.ImplementationAcceptsCancellation
            );
            var fallbackArguments = AppendCancellationToken(
                arguments,
                query.CycleFallbackAcceptsCancellation
            );
            var fallback = query.CycleFallbackName is null
                ? "null"
                : $"static (database, key) => database.{query.CycleFallbackName}({fallbackArguments})";
            factory =
                $"new(this, Runtime, \"{method.Name}\", static (database, key) => database.{query.ImplementationName}({implementationArguments}), {keyComparer}, {valueComparer}, {fallback}, {query.CycleMaxIterations})";
        }

        builder.AppendLine($"{tableType} Get_{method.Name}_Table()");
        using (builder.BeginIndentScope())
        {
            builder.AppendLine(
                $"=> global::System.Threading.Volatile.Read(ref {field}) ?? Initialize_{method.Name}_Table();"
            );
        }
        builder.AppendLine(
            "[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]"
        );
        builder.AppendLine($"{tableType} Initialize_{method.Name}_Table()");
        using (builder.BeginIndentScope())
        {
            builder.AppendLine(
                $"=> global::System.Threading.LazyInitializer.EnsureInitialized(ref {field}, ref {sync}, () => {factory})!;"
            );
        }
        builder.AppendLine();
    }

    static void RenderUpdate(
        CodeBuilder builder,
        string databaseType,
        ImmutableArray<QueryModel> queries,
        ImmutableArray<TacosTypeModel> tacosTypes
    )
    {
        var inputs = queries.Where(query => query.Kind is QueryKind.Input).ToArray();
        builder.AppendLine("public Update BeginUpdate() => new(this, Runtime.BeginUpdate());");
        builder.AppendLine();
        using (
            builder.BeginBlockScope(
                "public sealed partial class Update : global::System.IDisposable"
            )
        )
        {
            builder.AppendLine($"readonly {databaseType} database;");
            builder.AppendLine("readonly global::Tacos.TacosUpdateTransaction transaction;");
            builder.AppendLine();
            using (
                builder.BeginBlockScope(
                    $"internal Update({databaseType} database, global::Tacos.TacosUpdateTransaction transaction)"
                )
            )
            {
                builder.AppendLine("this.database = database;");
                builder.AppendLine("this.transaction = transaction;");
            }

            foreach (var input in inputs)
            {
                var method = input.Method;
                builder.AppendLine();
                builder.AppendLine(
                    $"public void Set{method.Name}({AppendValueAndDurability(method)})"
                );
                using (builder.BeginIndentScope())
                {
                    builder.AppendLine(
                        $"=> transaction.Set(database.Get_{method.Name}_Table(), {KeyExpression(method)}, value, durability);"
                    );
                }
            }

            foreach (var type in tacosTypes.Where(type => type.Kind is TacosTypeKind.Input))
            {
                foreach (var property in type.Properties)
                {
                    builder.AppendLine();
                    builder.AppendLine(
                        $"public void Set{type.IdName}{property.Name}({type.IdType} id, {TypeName(property.Type)} value, global::Tacos.Durability durability = global::Tacos.Durability.Low)"
                    );
                    using (builder.BeginIndentScope())
                    {
                        builder.AppendLine(
                            $"=> transaction.Set(database.Get_{type.IdName}_{property.Name}_Table(), id, value, durability);"
                        );
                    }
                }
            }

            builder.AppendLine();
            builder.AppendLine("public void Commit() => transaction.Commit();");
            builder.AppendLine("public void Dispose() => transaction.Dispose();");
        }
        builder.AppendLine();
    }

    static void RenderInterned(CodeBuilder builder, QueryModel query)
    {
        var method = query.Method;
        var valueType = TypeName(method.Parameters[0].Type);
        var tagType = TypeName(method.Parameters[0].Type);
        var idType = TypeName(method.ReturnType);
        var field = $"__tacos_{method.Name}";
        var comparer = ComparerExpression(query.ValueComparer ?? query.KeyComparer);
        var accessibility = AccessibilityText(method.DeclaredAccessibility);
        builder.AppendLine(
            $"readonly global::Tacos.TacosInternPool<{tagType}, {valueType}> {field} = new({comparer});"
        );
        builder.AppendLine();
        builder.AppendLine(
            $"{accessibility} partial {idType} {method.Name}({ParameterList(method)})"
        );
        using (builder.BeginIndentScope())
        {
            builder.AppendLine($"=> {field}.Intern({ParameterName(method.Parameters[0])});");
        }
        builder.AppendLine();
        builder.AppendLine($"public {valueType} Resolve{method.Name}({idType} id)");
        using (builder.BeginIndentScope())
        {
            builder.AppendLine($"=> {field}.Resolve(id);");
        }
        builder.AppendLine();
    }

    static void RenderEntity(CodeBuilder builder, QueryModel query)
    {
        var method = query.Method;
        var keyType = TypeName(method.Parameters[0].Type);
        var valueTypeSymbol = method.Parameters[1].Type;
        var valueType = TypeName(valueTypeSymbol);
        var tagType = valueType;
        var idType = TypeName(method.ReturnType);
        var field = $"__tacos_{method.Name}";
        var tableType = $"global::Tacos.TrackedEntityTable<{tagType}, {keyType}, {valueType}>";
        var tableAccessor = $"Get_{method.Name}_EntityTable()";
        var keyComparer = ComparerExpression(query.KeyComparer);
        var valueComparer = ComparerExpression(query.ValueComparer);
        var accessibility = AccessibilityText(method.DeclaredAccessibility);
        builder.AppendLine($"{tableType}? {field};");
        builder.AppendLine($"object? {field}_sync;");
        builder.AppendLine();
        builder.AppendLine($"{tableType} {tableAccessor}");
        using (builder.BeginIndentScope())
        {
            builder.AppendLine(
                $"=> global::System.Threading.Volatile.Read(ref {field}) ?? global::System.Threading.LazyInitializer.EnsureInitialized(ref {field}, ref {field}_sync, () => new(Runtime, {keyComparer}, {valueComparer}, {(query.Kind is QueryKind.Entity ? "true" : "false")}))!;"
            );
        }
        builder.AppendLine();
        builder.AppendLine(
            $"{accessibility} partial {idType} {method.Name}({ParameterList(method)})"
        );
        using (builder.BeginIndentScope())
        {
            builder.AppendLine(
                $"=> {tableAccessor}.Track({ParameterName(method.Parameters[0])}, {ParameterName(method.Parameters[1])});"
            );
        }
        builder.AppendLine();
        builder.AppendLine(
            $"public bool TryResolve{method.Name}({idType} id, out {valueType} value)"
        );
        using (builder.BeginIndentScope())
        {
            builder.AppendLine($"=> {tableAccessor}.TryResolve(id, out value);");
        }
        builder.AppendLine();
        var properties = valueTypeSymbol
            .GetMembers()
            .OfType<IPropertySymbol>()
            .Where(property =>
                !property.IsStatic
                && !property.IsIndexer
                && property.GetMethod?.DeclaredAccessibility is Accessibility.Public
            )
            .OrderBy(property => property.Name)
            .ToArray();
        for (var index = 0; index < properties.Length; index++)
        {
            var property = properties[index];
            builder.AppendLine(
                $"public {TypeName(property.Type)} Get{method.Name}{property.Name}({idType} id)"
            );
            using (builder.BeginIndentScope())
            {
                builder.AppendLine(
                    $"=> {tableAccessor}.GetField(id, {index}, static value => value.{property.Name});"
                );
            }
            builder.AppendLine();
        }
    }

    static void RenderTacosType(CodeBuilder builder, TacosTypeModel type)
    {
        switch (type.Kind)
        {
            case TacosTypeKind.Input:
                RenderInputType(builder, type);
                break;
            case TacosTypeKind.Interned:
                RenderInternedType(builder, type);
                break;
            case TacosTypeKind.Tracked:
                RenderTrackedType(builder, type);
                break;
        }
    }

    static void RenderInputType(CodeBuilder builder, TacosTypeModel type)
    {
        builder.AppendLine(
            $"readonly global::Tacos.InputIdPool<{type.SchemaType}> __tacos_{type.IdName}_ids = new();"
        );
        foreach (var property in type.Properties)
        {
            var tableType = $"global::Tacos.InputTable<{type.IdType}, {TypeName(property.Type)}>";
            var comparer = ComparerExpression(GetComparer(property, ComparerAttributeName));
            builder.AppendLine($"{tableType}? __tacos_{type.IdName}_{property.Name};");
            builder.AppendLine($"object? __tacos_{type.IdName}_{property.Name}_sync;");
            builder.AppendLine($"internal {tableType} Get_{type.IdName}_{property.Name}_Table()");
            using (builder.BeginIndentScope())
            {
                builder.AppendLine(
                    $"=> global::System.Threading.Volatile.Read(ref __tacos_{type.IdName}_{property.Name}) ?? global::System.Threading.LazyInitializer.EnsureInitialized(ref __tacos_{type.IdName}_{property.Name}, ref __tacos_{type.IdName}_{property.Name}_sync, () => new(Runtime, \"{type.IdName}.{property.Name}\", null, {comparer}))!;"
                );
            }
        }
        builder.AppendLine();
        builder.AppendLine(
            $"internal {type.IdType} Allocate{type.IdName}() => __tacos_{type.IdName}_ids.Create();"
        );
        builder.AppendLine($"public {type.IdType} Create{type.IdName}({TypeParameterList(type)})");
        using (builder.BeginBlockScope())
        {
            builder.AppendLine($"var id = Allocate{type.IdName}();");
            builder.AppendLine("using var transaction = Runtime.BeginUpdate();");
            foreach (var property in type.Properties)
            {
                builder.AppendLine(
                    $"transaction.Set(Get_{type.IdName}_{property.Name}_Table(), id, {ParameterName(property)}, global::Tacos.Durability.Low);"
                );
            }
            builder.AppendLine("transaction.Commit();");
            builder.AppendLine("return id;");
        }
        foreach (var property in type.Properties)
        {
            builder.AppendLine();
            builder.AppendLine(
                $"public {TypeName(property.Type)} Get{type.IdName}{property.Name}({type.IdType} id) => Get_{type.IdName}_{property.Name}_Table().Get(id);"
            );
            builder.AppendLine(
                $"public void Set{type.IdName}{property.Name}({type.IdType} id, {TypeName(property.Type)} value, global::Tacos.Durability durability = global::Tacos.Durability.Low) => Get_{type.IdName}_{property.Name}_Table().Set(id, value, durability);"
            );
        }
        builder.AppendLine();
    }

    static void RenderInternedType(CodeBuilder builder, TacosTypeModel type)
    {
        builder.AppendLine(
            $"readonly global::Tacos.TacosInternPool<{type.SchemaType}, {type.SchemaType}> __tacos_{type.IdName} = new();"
        );
        builder.AppendLine(
            $"public {type.IdType} Intern{type.IdName}({TypeParameterList(type)}) => __tacos_{type.IdName}.Intern({ConstructSchema(type)});"
        );
        foreach (var property in type.Properties)
        {
            builder.AppendLine(
                $"public {TypeName(property.Type)} Get{type.IdName}{property.Name}({type.IdType} id) => __tacos_{type.IdName}.Resolve(id).{property.Name};"
            );
        }
        builder.AppendLine();
    }

    static void RenderTrackedType(CodeBuilder builder, TacosTypeModel type)
    {
        var identity = type.IdentityProperties;
        var keyType = identity.Length switch
        {
            0 => "int",
            1 => TypeName(identity[0].Type),
            _ => $"({string.Join(", ", identity.Select(property => TypeName(property.Type)))})",
        };
        var keyExpression = identity.Length switch
        {
            0 => "0",
            1 => ParameterName(identity[0]),
            _ => $"({string.Join(", ", identity.Select(ParameterName))})",
        };
        var tableType =
            $"global::Tacos.TrackedEntityTable<{type.SchemaType}, {keyType}, {type.SchemaType}>";
        builder.AppendLine($"{tableType}? __tacos_{type.IdName};");
        builder.AppendLine($"object? __tacos_{type.IdName}_sync;");
        builder.AppendLine($"{tableType} Get_{type.IdName}_Table()");
        using (builder.BeginIndentScope())
        {
            builder.AppendLine(
                $"=> global::System.Threading.Volatile.Read(ref __tacos_{type.IdName}) ?? global::System.Threading.LazyInitializer.EnsureInitialized(ref __tacos_{type.IdName}, ref __tacos_{type.IdName}_sync, () => new(Runtime))!;"
            );
        }
        builder.AppendLine(
            $"public {type.IdType} Create{type.IdName}({TypeParameterList(type)}) => Get_{type.IdName}_Table().Track({keyExpression}, {ConstructSchema(type)});"
        );
        builder.AppendLine(
            $"public bool TryResolve{type.IdName}({type.IdType} id, out {type.SchemaType} value) => Get_{type.IdName}_Table().TryResolve(id, out value);"
        );
        for (var index = 0; index < type.Properties.Length; index++)
        {
            var property = type.Properties[index];
            var comparer = ComparerExpression(GetComparer(property, ComparerAttributeName));
            builder.AppendLine(
                $"public {TypeName(property.Type)} Get{type.IdName}{property.Name}({type.IdType} id) => Get_{type.IdName}_Table().GetField(id, {index}, static value => value.{property.Name}, {comparer});"
            );
        }
        builder.AppendLine();
    }

    static string TypeParameterList(TacosTypeModel type) =>
        string.Join(
            ", ",
            type.Properties.Select(property =>
                $"{TypeName(property.Type)} {ParameterName(property)}"
            )
        );

    static string TypeArgumentList(TacosTypeModel type) =>
        string.Join(", ", type.Properties.Select(ParameterName));

    static string ConstructSchema(TacosTypeModel type)
    {
        var constructor = type
            .Schema.InstanceConstructors.Where(constructor =>
                constructor.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal
                && constructor.Parameters.All(parameter =>
                    type.Properties.Any(property =>
                        string.Equals(
                            property.Name,
                            parameter.Name,
                            StringComparison.OrdinalIgnoreCase
                        ) && SymbolEqualityComparer.Default.Equals(property.Type, parameter.Type)
                    )
                )
            )
            .OrderByDescending(constructor => constructor.Parameters.Length)
            .FirstOrDefault();
        var arguments = constructor is null
            ? TypeArgumentList(type)
            : string.Join(
                ", ",
                constructor.Parameters.Select(parameter =>
                    ParameterName(
                        type.Properties.First(property =>
                            string.Equals(
                                property.Name,
                                parameter.Name,
                                StringComparison.OrdinalIgnoreCase
                            )
                            && SymbolEqualityComparer.Default.Equals(property.Type, parameter.Type)
                        )
                    )
                )
            );
        var initializers = type
            .Properties.Where(property =>
                property.SetMethod?.DeclaredAccessibility
                    is Accessibility.Public
                        or Accessibility.Internal
            )
            .Select(property => $"{property.Name} = {ParameterName(property)}")
            .ToArray();
        var initializer =
            initializers.Length == 0 ? "" : $" {{ {string.Join(", ", initializers)} }}";
        return $"new {type.SchemaType}({arguments}){initializer}";
    }

    static string ParameterName(IPropertySymbol property) =>
        "@" + char.ToLowerInvariant(property.Name[0]) + property.Name.Substring(1);

    static void RenderSnapshot(
        CodeBuilder builder,
        string databaseType,
        ImmutableArray<QueryModel> queries,
        ImmutableArray<TacosTypeModel> tacosTypes
    )
    {
        builder.AppendLine("public Snapshot CreateSnapshot() => new(this, Runtime.Snapshot());");
        builder.AppendLine();
        using (
            builder.BeginBlockScope(
                "public sealed partial class Snapshot : global::System.IDisposable"
            )
        )
        {
            builder.AppendLine($"readonly {databaseType} database;");
            builder.AppendLine("readonly global::Tacos.TacosSnapshot snapshot;");
            builder.AppendLine();
            using (
                builder.BeginBlockScope(
                    $"internal Snapshot({databaseType} database, global::Tacos.TacosSnapshot snapshot)"
                )
            )
            {
                builder.AppendLine("this.database = database;");
                builder.AppendLine("this.snapshot = snapshot;");
            }
            builder.AppendLine();
            builder.AppendLine("public long Revision => snapshot.Revision;");
            foreach (
                var query in queries.Where(query =>
                    query.Kind is QueryKind.Input or QueryKind.Tracked
                    && query.Method.DeclaredAccessibility is Accessibility.Public
                )
            )
            {
                var method = query.Method;
                builder.AppendLine();
                builder.AppendLine(
                    $"public {TypeName(method.ReturnType)} {method.Name}({ParameterList(method)})"
                );
                using (builder.BeginBlockScope())
                {
                    builder.AppendLine("using var read = snapshot.EnterRead();");
                    builder.AppendLine($"return database.{method.Name}({ArgumentList(method)});");
                }
            }
            foreach (var type in tacosTypes)
            {
                foreach (var property in type.Properties)
                {
                    builder.AppendLine();
                    builder.AppendLine(
                        $"public {TypeName(property.Type)} Get{type.IdName}{property.Name}({type.IdType} id)"
                    );
                    using (builder.BeginBlockScope())
                    {
                        builder.AppendLine("using var read = snapshot.EnterRead();");
                        builder.AppendLine($"return database.Get{type.IdName}{property.Name}(id);");
                    }
                }
            }
            builder.AppendLine();
            builder.AppendLine("public void Dispose() => snapshot.Dispose();");
        }
        builder.AppendLine();
    }

    static void RenderCacheMaintenance(CodeBuilder builder, ImmutableArray<QueryModel> queries)
    {
        var tracked = queries.Where(query => query.Kind is QueryKind.Tracked).ToArray();
        builder.AppendLine("public void ClearCaches()");
        using (builder.BeginIndentScope())
        {
            using (builder.BeginBlockScope("=> Runtime.MaintainCaches(() =>", "});"))
            {
                foreach (var query in tracked)
                {
                    builder.AppendLine(
                        $"global::System.Threading.Volatile.Read(ref __tacos_{query.Method.Name})?.Clear();"
                    );
                }
            }
        }
        builder.AppendLine();

        using (builder.BeginBlockScope("public bool ClearQueryCache(string queryName)"))
        {
            using (builder.BeginBlockScope("switch (queryName)"))
            {
                foreach (var query in tracked)
                {
                    var name = query.Method.Name;
                    builder.AppendLine($"case \"{name}\":");
                    using (builder.BeginIndentScope())
                    {
                        using (builder.BeginBlockScope("Runtime.MaintainCaches(() =>", "});"))
                        {
                            builder.AppendLine(
                                $"global::System.Threading.Volatile.Read(ref __tacos_{name})?.Clear();"
                            );
                        }
                        builder.AppendLine("return true;");
                    }
                }
                builder.AppendLine("default:");
                using (builder.BeginIndentScope())
                {
                    builder.AppendLine("return false;");
                }
            }
        }
        builder.AppendLine();

        using (builder.BeginBlockScope("public int TrimCaches(int maxIdleRevisions)"))
        {
            builder.AppendLine(
                "global::System.ArgumentOutOfRangeException.ThrowIfNegative(maxIdleRevisions);"
            );
            builder.AppendLine("var removed = 0;");
            using (builder.BeginBlockScope("Runtime.MaintainCaches(() =>", "});"))
            {
                builder.AppendLine("var cutoff = Runtime.Revision - maxIdleRevisions;");
                foreach (var query in tracked)
                {
                    builder.AppendLine(
                        $"removed += global::System.Threading.Volatile.Read(ref __tacos_{query.Method.Name})?.TrimOlderThan(cutoff) ?? 0;"
                    );
                }
            }
            builder.AppendLine("return removed;");
        }
        builder.AppendLine();

        using (
            builder.BeginBlockScope(
                "public global::Tacos.TacosCacheStatistics GetCacheStatistics()"
            )
        )
        {
            builder.AppendLine(
                $"var queries = new global::Tacos.TacosQueryCacheStatistics[{tracked.Length}];"
            );
            for (var index = 0; index < tracked.Length; index++)
            {
                var name = tracked[index].Method.Name;
                builder.AppendLine(
                    $"queries[{index}] = new(\"{name}\", global::System.Threading.Volatile.Read(ref __tacos_{name})?.Count ?? 0);"
                );
            }
            builder.AppendLine("return new(Runtime.Revision, queries);");
        }
    }

    static bool IsValidQuery(IMethodSymbol method) =>
        !method.IsStatic
        && !method.IsGenericMethod
        && method.IsPartialDefinition
        && method.Parameters.All(parameter => parameter.RefKind is RefKind.None)
        && !method.ReturnsVoid;

    static bool ReserveGeneratedNames(
        SourceProductionContext context,
        INamedTypeSymbol database,
        IMethodSymbol method,
        QueryKind kind,
        HashSet<string> generatedNames
    )
    {
        var names = GeneratedMemberNames(method, kind).ToArray();
        foreach (var name in names)
        {
            if (database.GetMembers(name).Length == 0 && !generatedNames.Contains(name))
            {
                continue;
            }

            context.ReportDiagnostic(
                Diagnostic.Create(
                    GeneratedMemberConflict,
                    method.Locations.FirstOrDefault(),
                    method.Name,
                    name,
                    database.Name
                )
            );
            return false;
        }

        foreach (var name in names)
        {
            generatedNames.Add(name);
        }

        return true;
    }

    static IEnumerable<string> GeneratedMemberNames(IMethodSymbol method, QueryKind kind)
    {
        var name = method.Name;
        switch (kind)
        {
            case QueryKind.Input:
                yield return $"Set{name}";
                yield return $"__tacos_{name}";
                yield return $"__tacos_{name}_sync";
                yield return $"Get_{name}_Table";
                yield return $"Initialize_{name}_Table";
                break;
            case QueryKind.Tracked:
                yield return $"{name}WithAccumulations";
                yield return $"__tacos_{name}";
                yield return $"__tacos_{name}_sync";
                yield return $"Get_{name}_Table";
                yield return $"Initialize_{name}_Table";
                break;
            case QueryKind.Interned:
                yield return $"Resolve{name}";
                yield return $"__tacos_{name}";
                break;
            case QueryKind.Entity:
            case QueryKind.InputEntity:
                yield return $"TryResolve{name}";
                yield return $"__tacos_{name}";
                yield return $"__tacos_{name}_sync";
                yield return $"Get_{name}_EntityTable";
                foreach (
                    var property in method
                        .Parameters[1]
                        .Type.GetMembers()
                        .OfType<IPropertySymbol>()
                        .Where(property =>
                            !property.IsStatic
                            && !property.IsIndexer
                            && property.GetMethod?.DeclaredAccessibility is Accessibility.Public
                        )
                )
                {
                    yield return $"Get{name}{property.Name}";
                }
                break;
        }

        if (kind is QueryKind.Input or QueryKind.Tracked && method.Parameters.Length > 1)
        {
            yield return $"__{name}Key";
        }
    }

    static bool HasImplementation(
        INamedTypeSymbol database,
        IMethodSymbol query,
        string name,
        out bool acceptsCancellation
    )
    {
        var implementation = database
            .GetMembers(name)
            .OfType<IMethodSymbol>()
            .FirstOrDefault(method =>
                !method.IsStatic
                && method.Parameters.Length is var count
                && (count == query.Parameters.Length || count == query.Parameters.Length + 1)
                && method
                    .Parameters.Zip(
                        query.Parameters,
                        (left, right) =>
                            SymbolEqualityComparer.Default.Equals(left.Type, right.Type)
                    )
                    .All(equal => equal)
                && (
                    method.Parameters.Length == query.Parameters.Length
                    || IsCancellationToken(method.Parameters[method.Parameters.Length - 1].Type)
                )
                && SymbolEqualityComparer.Default.Equals(method.ReturnType, query.ReturnType)
            );
        acceptsCancellation = implementation?.Parameters.Length == query.Parameters.Length + 1;
        return implementation is not null;
    }

    static bool IsCancellationToken(ITypeSymbol type) =>
        type.ToDisplayString() == "System.Threading.CancellationToken";

    static string AppendCancellationToken(string arguments, bool acceptsCancellation)
    {
        if (!acceptsCancellation)
            return arguments;
        return arguments.Length == 0
            ? "database.Runtime.CancellationToken"
            : $"{arguments}, database.Runtime.CancellationToken";
    }

    static bool ValidateKeyComparer(
        SourceProductionContext context,
        IMethodSymbol method,
        INamedTypeSymbol? comparer
    )
    {
        if (comparer is null)
        {
            return true;
        }
        if (method.Parameters.Length != 1)
        {
            context.ReportDiagnostic(
                Diagnostic.Create(
                    InvalidComparer,
                    method.Locations.FirstOrDefault(),
                    comparer.Name,
                    method.Name
                )
            );
            return false;
        }
        return ValidateComparer(context, method, comparer, method.Parameters[0].Type);
    }

    static bool ValidateComparer(
        SourceProductionContext context,
        IMethodSymbol method,
        INamedTypeSymbol? comparer,
        ITypeSymbol target
    )
    {
        if (comparer is null)
        {
            return true;
        }
        var constructible = comparer.InstanceConstructors.Any(constructor =>
            constructor.Parameters.Length == 0
            && constructor.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal
        );
        var validInterface = comparer.AllInterfaces.Any(item =>
            item.OriginalDefinition.ToDisplayString()
                == "System.Collections.Generic.IEqualityComparer<T>"
            && SymbolEqualityComparer.Default.Equals(item.TypeArguments[0], target)
        );
        if (constructible && validInterface)
        {
            return true;
        }
        context.ReportDiagnostic(
            Diagnostic.Create(
                InvalidComparer,
                method.Locations.FirstOrDefault(),
                comparer.Name,
                method.Name
            )
        );
        return false;
    }

    static INamedTypeSymbol? GetComparer(IMethodSymbol method, string attributeName) =>
        method
            .GetAttributes()
            .FirstOrDefault(attribute =>
                attribute.AttributeClass?.ToDisplayString() == attributeName
            )
            ?.ConstructorArguments.FirstOrDefault()
            .Value as INamedTypeSymbol;

    static INamedTypeSymbol? GetComparer(ISymbol symbol, string attributeName) =>
        symbol
            .GetAttributes()
            .FirstOrDefault(attribute =>
                attribute.AttributeClass?.ToDisplayString() == attributeName
            )
            ?.ConstructorArguments.FirstOrDefault()
            .Value as INamedTypeSymbol;

    static QueryKind GetQueryKind(IMethodSymbol method)
    {
        foreach (var attribute in method.GetAttributes())
        {
            var name = attribute.AttributeClass?.ToDisplayString();
            if (name == TrackedAttributeName)
                return QueryKind.Tracked;
        }
        return QueryKind.None;
    }

    static ImmutableArray<TacosTypeModel> GetRegisteredTypes(
        SourceProductionContext context,
        INamedTypeSymbol database
    )
    {
        var result = ImmutableArray.CreateBuilder<TacosTypeModel>();
        foreach (var attribute in database.GetAttributes())
        {
            var name = attribute.AttributeClass?.ToDisplayString();
            var kind = name switch
            {
                TacosInputAttributeName => TacosTypeKind.Input,
                TacosInternAttributeName => TacosTypeKind.Interned,
                TacosTrackedAttributeName => TacosTypeKind.Tracked,
                _ => TacosTypeKind.None,
            };
            if (
                kind is TacosTypeKind.None
                || attribute.ConstructorArguments.Length != 1
                || attribute.ConstructorArguments[0].Value is not INamedTypeSymbol schema
            )
            {
                continue;
            }

            var expectedAttribute = kind switch
            {
                TacosTypeKind.Input => InputAttributeName,
                TacosTypeKind.Interned => InternedAttributeName,
                _ => TrackedAttributeName,
            };
            var schemaAttribute = schema
                .GetAttributes()
                .FirstOrDefault(item =>
                    item.AttributeClass?.ToDisplayString() == expectedAttribute
                );
            if (schemaAttribute is null)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        InvalidTacosType,
                        database.Locations.FirstOrDefault(),
                        schema.ToDisplayString()
                    )
                );
                continue;
            }

            var idName = schema.Name.EndsWith("Data", StringComparison.Ordinal)
                ? schema.Name.Substring(0, schema.Name.Length - 4)
                : schema.Name + "Id";
            var schemaType = TypeName(schema);
            var idType = kind switch
            {
                TacosTypeKind.Input => $"global::Tacos.InputId<{schemaType}>",
                TacosTypeKind.Interned => $"global::Tacos.InternId<{schemaType}>",
                _ => $"global::Tacos.TrackedId<{schemaType}>",
            };
            var properties = schema
                .GetMembers()
                .OfType<IPropertySymbol>()
                .Where(property =>
                    !property.IsStatic
                    && !property.IsIndexer
                    && property.GetMethod?.DeclaredAccessibility is Accessibility.Public
                )
                .OrderBy(property =>
                    property.Locations.FirstOrDefault()?.SourceSpan.Start ?? int.MaxValue
                )
                .ToImmutableArray();
            if (properties.Length == 0)
            {
                context.ReportDiagnostic(
                    Diagnostic.Create(
                        InvalidTacosType,
                        schema.Locations.FirstOrDefault(),
                        schema.ToDisplayString()
                    )
                );
                continue;
            }
            var identities = properties
                .Where(property =>
                    property
                        .GetAttributes()
                        .Any(item =>
                            item.AttributeClass?.ToDisplayString() == IdentityAttributeName
                        )
                )
                .ToImmutableArray();
            result.Add(new TacosTypeModel(kind, schema, idName, idType, properties, identities));
        }

        return result.ToImmutable();
    }

    static bool ValidateRegisteredIds(
        SourceProductionContext context,
        INamedTypeSymbol database,
        ImmutableArray<QueryModel>.Builder queries,
        ImmutableArray<TacosTypeModel> registeredTypes
    )
    {
        var valid = true;
        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var query in queries)
        {
            foreach (var parameter in query.Method.Parameters)
                ValidateRegisteredIds(parameter.Type, query.Method);
            ValidateRegisteredIds(query.Method.ReturnType, query.Method);
        }

        return valid;

        void ValidateRegisteredIds(ITypeSymbol type, IMethodSymbol method)
        {
            if (type is IArrayTypeSymbol array)
            {
                ValidateRegisteredIds(array.ElementType, method);
                return;
            }
            if (type is not INamedTypeSymbol named)
            {
                return;
            }
            foreach (var argument in named.TypeArguments)
                ValidateRegisteredIds(argument, method);

            var kind = named.OriginalDefinition.ToDisplayString() switch
            {
                "Tacos.InputId<T>" => TacosTypeKind.Input,
                "Tacos.InternId<T>" => TacosTypeKind.Interned,
                "Tacos.TrackedId<T>" => TacosTypeKind.Tracked,
                _ => TacosTypeKind.None,
            };
            if (kind is TacosTypeKind.None || named.TypeArguments[0] is not INamedTypeSymbol schema)
                return;

            if (
                registeredTypes.Any(item =>
                    item.Kind == kind && SymbolEqualityComparer.Default.Equals(item.Schema, schema)
                )
            )
                return;

            var key = $"{method.Name}:{kind}:{GetMetadataName(schema)}";
            if (!reported.Add(key))
                return;
            valid = false;
            var (label, attribute) = kind switch
            {
                TacosTypeKind.Input => ("Input", "TacosInput"),
                TacosTypeKind.Interned => ("Interned", "TacosIntern"),
                _ => ("Tracked", "TacosTracked"),
            };
            context.ReportDiagnostic(
                Diagnostic.Create(
                    UnregisteredIdType,
                    method.Locations.FirstOrDefault(),
                    label,
                    schema.ToDisplayString(),
                    method.Name,
                    database.Name,
                    attribute
                )
            );
        }
    }

    static bool IsValidInterned(IMethodSymbol method) =>
        IsValidQuery(method)
        && method.Parameters.Length == 1
        && method.ReturnType
            is INamedTypeSymbol
            {
                OriginalDefinition.Name: "InternId",
                OriginalDefinition.ContainingNamespace.Name: "Tacos",
                TypeArguments.Length: 1,
            } returnType
        && SymbolEqualityComparer.Default.Equals(
            returnType.TypeArguments[0],
            method.Parameters[0].Type
        );

    static bool IsValidEntity(IMethodSymbol method) =>
        IsValidQuery(method)
        && method.Parameters.Length == 2
        && method.ReturnType
            is INamedTypeSymbol
            {
                OriginalDefinition.Name: "TrackedId",
                OriginalDefinition.ContainingNamespace.Name: "Tacos",
                TypeArguments.Length: 1,
            } returnType
        && SymbolEqualityComparer.Default.Equals(
            returnType.TypeArguments[0],
            method.Parameters[1].Type
        );

    static string GetImplementationName(IMethodSymbol method)
    {
        var attribute = method
            .GetAttributes()
            .First(item => item.AttributeClass?.ToDisplayString() == TrackedAttributeName);
        return attribute
                .NamedArguments.FirstOrDefault(argument => argument.Key == "Implementation")
                .Value.Value as string
            ?? $"{method.Name}Core";
    }

    static string KeyType(IMethodSymbol method) =>
        method.Parameters.Length switch
        {
            0 => "global::System.ValueTuple",
            1 => TypeName(method.Parameters[0].Type),
            _ => $"__{method.Name}Key",
        };

    static string KeyExpression(IMethodSymbol method) =>
        method.Parameters.Length switch
        {
            0 => "default",
            1 => ParameterName(method.Parameters[0]),
            _ => $"new __{method.Name}Key({ArgumentList(method)})",
        };

    static string ParameterList(IMethodSymbol method) =>
        string.Join(
            ", ",
            method.Parameters.Select(parameter =>
                $"{TypeName(parameter.Type)} {ParameterName(parameter)}"
            )
        );

    static string ArgumentList(IMethodSymbol method) =>
        string.Join(", ", method.Parameters.Select(ParameterName));

    static string AppendValueAndDurability(IMethodSymbol method)
    {
        var prefix = ParameterList(method);
        if (prefix.Length != 0)
            prefix += ", ";
        return $"{prefix}{TypeName(method.ReturnType)} value, global::Tacos.Durability durability = global::Tacos.Durability.Low";
    }

    static string ParameterName(IParameterSymbol parameter) => $"@{parameter.Name}";

    static string TypeName(ITypeSymbol type) =>
        type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    static string ComparerExpression(INamedTypeSymbol? comparer) =>
        comparer is null ? "null" : $"new {TypeName(comparer)}()";

    static string? GetCycleFallbackName(IMethodSymbol method) =>
        method
            .GetAttributes()
            .FirstOrDefault(attribute =>
                attribute.AttributeClass?.ToDisplayString() == TrackedAttributeName
            )
            ?.NamedArguments.FirstOrDefault(argument => argument.Key == "CycleFallback")
            .Value.Value as string;

    static int GetCycleMaxIterations(IMethodSymbol method) =>
        method
            .GetAttributes()
            .FirstOrDefault(attribute =>
                attribute.AttributeClass?.ToDisplayString() == TrackedAttributeName
            )
            ?.NamedArguments.FirstOrDefault(argument => argument.Key == "CycleMaxIterations")
            .Value.Value as int?
        ?? 0;

    static bool DerivesFromTacosDatabase(INamedTypeSymbol type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == "Tacos.TacosDatabase")
                return true;
        }
        return false;
    }

    static string AccessibilityText(Accessibility accessibility) =>
        accessibility switch
        {
            Accessibility.Public => "public",
            Accessibility.Internal => "internal",
            Accessibility.Protected => "protected",
            Accessibility.ProtectedOrInternal => "protected internal",
            Accessibility.ProtectedAndInternal => "protected",
            _ => "private",
        };

    static string GetMetadataName(INamedTypeSymbol type) =>
        TypeName(type).Replace("global::", string.Empty).Replace('<', '_').Replace('>', '_');

    static DiagnosticDescriptor CreateDiagnostic(string id, string title, string message) =>
        new(id, title, message, "Tacos", DiagnosticSeverity.Error, true);

    enum QueryKind
    {
        None,
        Input,
        Tracked,
        Interned,
        Entity,
        InputEntity,
    }

    enum TacosTypeKind
    {
        None,
        Input,
        Interned,
        Tracked,
    }

    sealed class TacosTypeModel(
        TacosTypeKind kind,
        INamedTypeSymbol schema,
        string idName,
        string idType,
        ImmutableArray<IPropertySymbol> properties,
        ImmutableArray<IPropertySymbol> identityProperties
    )
    {
        internal TacosTypeKind Kind { get; } = kind;
        internal INamedTypeSymbol Schema { get; } = schema;
        internal string SchemaType { get; } = TypeName(schema);
        internal string IdName { get; } = idName;
        internal string IdType { get; } = idType;
        internal ImmutableArray<IPropertySymbol> Properties { get; } = properties;
        internal ImmutableArray<IPropertySymbol> IdentityProperties { get; } = identityProperties;
    }

    sealed class QueryModel(
        IMethodSymbol method,
        QueryKind kind,
        string? implementationName,
        string? cycleFallbackName,
        int cycleMaxIterations,
        bool implementationAcceptsCancellation,
        bool cycleFallbackAcceptsCancellation,
        INamedTypeSymbol? keyComparer,
        INamedTypeSymbol? valueComparer
    )
    {
        internal IMethodSymbol Method { get; } = method;
        internal QueryKind Kind { get; } = kind;
        internal string? ImplementationName { get; } = implementationName;
        internal string? CycleFallbackName { get; } = cycleFallbackName;
        internal int CycleMaxIterations { get; } = cycleMaxIterations;
        internal bool ImplementationAcceptsCancellation { get; } =
            implementationAcceptsCancellation;
        internal bool CycleFallbackAcceptsCancellation { get; } = cycleFallbackAcceptsCancellation;
        internal INamedTypeSymbol? KeyComparer { get; } = keyComparer;
        internal INamedTypeSymbol? ValueComparer { get; } = valueComparer;
    }
}
