namespace Calc;

[Input]
public readonly record struct SourceProgramData(string Text);

[Interned]
public readonly record struct IdentifierData(string Text);

[Tracked]
public readonly record struct FunctionData(
    [property: Identity] Identifier Name,
    Identifier[] Parameters,
    Expression Body
);

[Tracked]
public readonly record struct ProgramData(
    [property: Identity] SourceProgram Source,
    Statement[] Statements
);

public abstract record Statement;

public sealed record FunctionStatement(CalcFunction Function) : Statement;

public sealed record PrintStatement(Expression Expression) : Statement;

public abstract record Expression;

public sealed record NumberExpression(double Value) : Expression;

public sealed record VariableExpression(Identifier Name) : Expression;

public sealed record CallExpression(Identifier Function, Expression[] Arguments) : Expression;

public sealed record BinaryExpression(Expression Left, BinaryOperator Operator, Expression Right)
    : Expression;

public enum BinaryOperator : byte
{
    Add,
    Subtract,
    Multiply,
    Divide,
}

public readonly record struct Diagnostic(int Start, int End, string Message);
