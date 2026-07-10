using System.Globalization;

namespace Calc;

sealed class Parser(CalcDatabase database, string text)
{
    int position;

    internal CalcProgram Parse(SourceProgram source)
    {
        var statements = new List<Statement>();
        while (Peek().Kind is not TokenKind.End)
        {
            try
            {
                statements.Add(ParseStatement());
            }
            catch (ParseException exception)
            {
                database.Report(
                    new Diagnostic(exception.Position, exception.Position, exception.Message)
                );
                SkipLine();
            }
        }
        return database.CreateProgram(source, statements.ToArray());
    }

    Statement ParseStatement()
    {
        if (Take(TokenKind.Fn))
        {
            var name = Identifier();
            Expect(TokenKind.LeftParen);
            var parameters = new List<Identifier>();
            if (!Take(TokenKind.RightParen))
            {
                do
                {
                    parameters.Add(Identifier());
                } while (Take(TokenKind.Comma));
                Expect(TokenKind.RightParen);
            }
            Expect(TokenKind.Equals);
            var body = ParseExpression();
            return new FunctionStatement(database.CreateFunction(name, parameters.ToArray(), body));
        }
        if (Take(TokenKind.Print))
            return new PrintStatement(ParseExpression());
        throw Error("expected 'fn' or 'print'");
    }

    Expression ParseExpression(int minimumPrecedence = 0)
    {
        var left = ParsePrimary();
        while (
            TryBinary(Peek().Kind, out var op, out var precedence)
            && precedence >= minimumPrecedence
        )
        {
            Next();
            var right = ParseExpression(precedence + 1);
            left = new BinaryExpression(left, op, right);
        }
        return left;
    }

    Expression ParsePrimary()
    {
        var token = Next();
        if (token.Kind is TokenKind.Number)
            return new NumberExpression(double.Parse(token.Text, CultureInfo.InvariantCulture));
        if (token.Kind is TokenKind.LeftParen)
        {
            var expression = ParseExpression();
            Expect(TokenKind.RightParen);
            return expression;
        }
        if (token.Kind is not TokenKind.Identifier)
            throw Error("expected an expression");

        var identifier = database.InternIdentifier(token.Text);
        if (!Take(TokenKind.LeftParen))
            return new VariableExpression(identifier);
        var arguments = new List<Expression>();
        if (!Take(TokenKind.RightParen))
        {
            do
            {
                arguments.Add(ParseExpression());
            } while (Take(TokenKind.Comma));
            Expect(TokenKind.RightParen);
        }
        return new CallExpression(identifier, arguments.ToArray());
    }

    Identifier Identifier()
    {
        var token = Next();
        if (token.Kind is not TokenKind.Identifier)
            throw Error("expected an identifier");
        return database.InternIdentifier(token.Text);
    }

    Token Peek()
    {
        var saved = position;
        var token = Next();
        position = saved;
        return token;
    }

    Token Next()
    {
        while (position < text.Length && char.IsWhiteSpace(text[position]))
            position++;
        if (position >= text.Length)
            return new(TokenKind.End, string.Empty);
        var start = position;
        var character = text[position++];
        if (char.IsLetter(character) || character == '_')
        {
            while (
                position < text.Length
                && (char.IsLetterOrDigit(text[position]) || text[position] == '_')
            )
                position++;
            var value = text[start..position];
            return new(
                value switch
                {
                    "fn" => TokenKind.Fn,
                    "print" => TokenKind.Print,
                    _ => TokenKind.Identifier,
                },
                value
            );
        }
        if (char.IsDigit(character) || character == '.')
        {
            while (
                position < text.Length && (char.IsDigit(text[position]) || text[position] == '.')
            )
                position++;
            return new(TokenKind.Number, text[start..position]);
        }
        return new(
            character switch
            {
                '(' => TokenKind.LeftParen,
                ')' => TokenKind.RightParen,
                ',' => TokenKind.Comma,
                '=' => TokenKind.Equals,
                '+' => TokenKind.Plus,
                '-' => TokenKind.Minus,
                '*' => TokenKind.Star,
                '/' => TokenKind.Slash,
                _ => TokenKind.Invalid,
            },
            character.ToString()
        );
    }

    bool Take(TokenKind kind)
    {
        if (Peek().Kind != kind)
            return false;
        Next();
        return true;
    }

    void Expect(TokenKind kind)
    {
        if (!Take(kind))
            throw Error($"expected {kind}");
    }

    void SkipLine()
    {
        while (position < text.Length && text[position] != '\n')
            position++;
    }

    ParseException Error(string message) => new(position, message);

    static bool TryBinary(TokenKind kind, out BinaryOperator op, out int precedence)
    {
        (op, precedence) = kind switch
        {
            TokenKind.Plus => (BinaryOperator.Add, 1),
            TokenKind.Minus => (BinaryOperator.Subtract, 1),
            TokenKind.Star => (BinaryOperator.Multiply, 2),
            TokenKind.Slash => (BinaryOperator.Divide, 2),
            _ => (default, -1),
        };
        return precedence >= 0;
    }

    readonly record struct Token(TokenKind Kind, string Text);

    sealed class ParseException(int position, string message) : Exception(message)
    {
        internal int Position { get; } = position;
    }

    enum TokenKind : byte
    {
        Invalid,
        End,
        Identifier,
        Number,
        Fn,
        Print,
        LeftParen,
        RightParen,
        Comma,
        Equals,
        Plus,
        Minus,
        Star,
        Slash,
    }
}
