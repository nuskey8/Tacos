using Calc;

const string original = """
    fn area_rectangle(w, h) = w * h
    fn area_circle(r) = 3.14 * r * r
    print area_rectangle(3, 4)
    print area_circle(1)
    print 11 * 2
    """;

var database = new CalcDatabase();
var source = database.CreateSourceProgram(original);
Run(database, source, "first run");
Run(database, source, "memoized run");

database.SetSourceProgramText(source, original.Replace("11 * 2", "11 * 3"));
Run(database, source, "after editing one expression");

static void Run(CalcDatabase database, SourceProgram source, string title)
{
    var program = database.Parse(source);
    var result = database.ExecuteWithAccumulations(program);

    Console.WriteLine($"{title}:");
    foreach (var value in result.Value)
    {
        Console.WriteLine($"  {value}");
    }

    foreach (var diagnostic in result.GetAccumulated<Diagnostic>())
    {
        Console.Error.WriteLine($"  error: {diagnostic.Message}");
    }

    Console.WriteLine(
        $"  executions: parse={database.ParseExecutions}, check={database.CheckExecutions}, execute={database.ExecuteExecutions}"
    );
}
