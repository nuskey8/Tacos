using System.Text;

namespace Tacos.SourceGenerator;

internal sealed class CodeBuilder
{
    public readonly ref struct IndentScope
    {
        readonly CodeBuilder source;

        public IndentScope(CodeBuilder source, string? startLine = null)
        {
            this.source = source;
            if (startLine != null)
            {
                source.AppendLine(startLine);
            }

            source.IncreaseIndent();
        }

        public void Dispose()
        {
            source.DecreaseIndent();
        }
    }

    public readonly ref struct BlockScope
    {
        readonly CodeBuilder source;
        readonly string endLine;

        public BlockScope(CodeBuilder source, string? startLine = null, string endLine = "}")
        {
            this.source = source;
            this.endLine = endLine;
            if (startLine != null)
            {
                source.AppendLine(startLine);
            }

            source.BeginBlock();
        }

        public void Dispose()
        {
            source.EndBlock(endLine);
        }
    }

    readonly StringBuilder buffer = new();
    int indentLevel;
    bool atLineStart = true;

    public IndentScope BeginIndentScope(string? startLine = null)
    {
        return new(this, startLine);
    }

    public BlockScope BeginBlockScope(string? startLine = null, string endLine = "}")
    {
        return new(this, startLine, endLine);
    }

    public CodeBuilder Append(string value, bool indent = true)
    {
        if (indent && atLineStart)
        {
            buffer.Append(new string(' ', indentLevel * 4));
        }
        buffer.Append(value);
        atLineStart = false;
        return this;
    }

    public CodeBuilder Append(char value, bool indent = true) => Append(value.ToString(), indent);

    public CodeBuilder Append(int value, bool indent = true) => Append(value.ToString(), indent);

    public CodeBuilder AppendLine(string? value = null, bool indent = true)
    {
        if (string.IsNullOrEmpty(value))
        {
            buffer.AppendLine();
        }
        else if (indent && atLineStart)
        {
            buffer.Append(new string(' ', indentLevel * 4));
            buffer.AppendLine(value);
        }
        else
        {
            buffer.AppendLine(value);
        }
        atLineStart = true;
        return this;
    }

    public void AppendByteArrayString(byte[] bytes)
    {
        buffer.Append("{ ");
        var first = true;
        foreach (var x in bytes)
        {
            if (!first)
            {
                buffer.Append(", ");
            }

            buffer.Append(x);
            first = false;
        }

        buffer.Append(" }");
    }

    public override string ToString()
    {
        return buffer.ToString();
    }

    public void IncreaseIndent()
    {
        indentLevel++;
    }

    public void DecreaseIndent()
    {
        if (indentLevel > 0)
        {
            indentLevel--;
        }
    }

    public void BeginBlock()
    {
        AppendLine("{");
        IncreaseIndent();
    }

    public void EndBlock(string endLine = "}")
    {
        DecreaseIndent();
        AppendLine(endLine);
    }

    public void Clear()
    {
        buffer.Clear();
        indentLevel = 0;
        atLineStart = true;
    }
}
