namespace Calc;

[TacosInput(typeof(SourceProgramData))]
[TacosIntern(typeof(IdentifierData))]
[TacosTracked(typeof(FunctionData))]
[TacosTracked(typeof(ProgramData))]
public sealed partial class CalcDatabase : TacosDatabase
{
    int parseExecutions;
    int checkExecutions;
    int executeExecutions;

    public int ParseExecutions => Volatile.Read(ref parseExecutions);
    public int CheckExecutions => Volatile.Read(ref checkExecutions);
    public int ExecuteExecutions => Volatile.Read(ref executeExecutions);

    [Tracked]
    public partial CalcProgram Parse(SourceProgram source);

    [Tracked]
    public partial bool Check(CalcProgram program);

    [Tracked]
    public partial double[] Execute(CalcProgram program);

    CalcProgram ParseCore(SourceProgram source)
    {
        Interlocked.Increment(ref parseExecutions);
        return new Parser(this, GetSourceProgramText(source)).Parse(source);
    }

    bool CheckCore(CalcProgram program)
    {
        Interlocked.Increment(ref checkExecutions);
        var functions = new Dictionary<Identifier, CalcFunction>();
        var valid = true;
        foreach (var statement in GetProgramStatements(program))
        {
            if (statement is not FunctionStatement functionStatement)
                continue;
            var function = functionStatement.Function;
            var name = GetFunctionName(function);
            if (!functions.TryAdd(name, function))
            {
                Report($"function '{GetIdentifierText(name)}' is defined more than once");
                valid = false;
            }
        }

        foreach (var statement in GetProgramStatements(program))
        {
            switch (statement)
            {
                case FunctionStatement functionStatement:
                    var function = functionStatement.Function;
                    var parameters = GetFunctionParameters(function).ToHashSet();
                    valid &= CheckExpression(GetFunctionBody(function), parameters, functions);
                    break;
                case PrintStatement print:
                    valid &= CheckExpression(print.Expression, [], functions);
                    break;
            }
        }
        return valid;
    }

    double[] ExecuteCore(CalcProgram program)
    {
        Interlocked.Increment(ref executeExecutions);
        if (!Check(program))
            return [];

        var functions = GetProgramStatements(program)
            .OfType<FunctionStatement>()
            .ToDictionary(item => GetFunctionName(item.Function), item => item.Function);
        return GetProgramStatements(program)
            .OfType<PrintStatement>()
            .Select(item =>
                Evaluate(item.Expression, new Dictionary<Identifier, double>(), functions)
            )
            .ToArray();
    }

    bool CheckExpression(
        Expression expression,
        HashSet<Identifier> variables,
        Dictionary<Identifier, CalcFunction> functions
    )
    {
        switch (expression)
        {
            case NumberExpression:
                return true;
            case VariableExpression variable when variables.Contains(variable.Name):
                return true;
            case VariableExpression variable:
                Report($"undefined variable '{GetIdentifierText(variable.Name)}'");
                return false;
            case BinaryExpression binary:
                return CheckExpression(binary.Left, variables, functions)
                    & CheckExpression(binary.Right, variables, functions);
            case CallExpression call:
                if (!functions.TryGetValue(call.Function, out var function))
                {
                    Report($"undefined function '{GetIdentifierText(call.Function)}'");
                    return false;
                }
                var expected = GetFunctionParameters(function).Length;
                var valid = true;
                if (call.Arguments.Length != expected)
                {
                    Report(
                        $"function '{GetIdentifierText(call.Function)}' expects {expected} arguments"
                    );
                    valid = false;
                }
                foreach (var argument in call.Arguments)
                    valid &= CheckExpression(argument, variables, functions);
                return valid;
            default:
                throw new InvalidOperationException();
        }
    }

    double Evaluate(
        Expression expression,
        Dictionary<Identifier, double> variables,
        Dictionary<Identifier, CalcFunction> functions
    ) =>
        expression switch
        {
            NumberExpression number => number.Value,
            VariableExpression variable => variables[variable.Name],
            BinaryExpression binary => Apply(
                Evaluate(binary.Left, variables, functions),
                binary.Operator,
                Evaluate(binary.Right, variables, functions)
            ),
            CallExpression call => EvaluateCall(call, variables, functions),
            _ => throw new InvalidOperationException(),
        };

    double EvaluateCall(
        CallExpression call,
        Dictionary<Identifier, double> callerVariables,
        Dictionary<Identifier, CalcFunction> functions
    )
    {
        var function = functions[call.Function];
        var parameters = GetFunctionParameters(function);
        var variables = new Dictionary<Identifier, double>();
        for (var index = 0; index < parameters.Length; index++)
            variables.Add(
                parameters[index],
                Evaluate(call.Arguments[index], callerVariables, functions)
            );
        return Evaluate(GetFunctionBody(function), variables, functions);
    }

    static double Apply(double left, BinaryOperator op, double right) =>
        op switch
        {
            BinaryOperator.Add => left + right,
            BinaryOperator.Subtract => left - right,
            BinaryOperator.Multiply => left * right,
            BinaryOperator.Divide => left / right,
            _ => throw new InvalidOperationException(),
        };

    void Report(string message) => Accumulate(new Diagnostic(0, 0, message));

    internal void Report(Diagnostic diagnostic) => Accumulate(diagnostic);
}
