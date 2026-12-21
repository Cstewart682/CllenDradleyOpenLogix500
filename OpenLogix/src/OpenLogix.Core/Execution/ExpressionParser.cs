using System;
using System.Globalization;

namespace OpenLogix.Core.Execution;

/// <summary>
/// Small integer-expression evaluator used by the CPT (Compute) instruction.
/// Grammar:
///   expr   := term (('+' | '-') term)*
///   term   := factor (('*' | '/') factor)*
///   factor := ('-' factor) | ('+' factor) | '(' expr ')' | number | address
/// Addresses are resolved through the caller-supplied callback (word value or constant);
/// the final result is truncated to 16 bits.
/// </summary>
public sealed class ExpressionParser
{
    private readonly string _text;
    private readonly Func<string, int> _resolveWord;
    private int _pos;

    public ExpressionParser(string text, Func<string, int> resolveWord)
    {
        _text = text ?? throw new ArgumentNullException(nameof(text));
        _resolveWord = resolveWord ?? throw new ArgumentNullException(nameof(resolveWord));
    }

    public int Evaluate()
    {
        long v = ParseExpr();
        SkipWs();
        if (_pos < _text.Length)
            throw new FormatException($"Unexpected character '{_text[_pos]}' at position {_pos + 1} in CPT expression.");
        return (short)v;
    }

    private long ParseExpr()
    {
        long v = ParseTerm();
        while (true)
        {
            if (Match('+')) v += ParseTerm();
            else if (Match('-')) v -= ParseTerm();
            else return v;
        }
    }

    private long ParseTerm()
    {
        long v = ParseFactor();
        while (true)
        {
            if (Match('*')) v *= ParseFactor();
            else if (Match('/'))
            {
                long d = ParseFactor();
                if (d == 0) throw new DivideByZeroException("Division by zero in CPT expression.");
                v /= d;
            }
            else return v;
        }
    }

    private long ParseFactor()
    {
        SkipWs();
        if (_pos >= _text.Length) throw new FormatException("Unexpected end of CPT expression.");

        char c = _text[_pos];

        if (c == '-') { _pos++; return -ParseFactor(); }
        if (c == '+') { _pos++; return ParseFactor(); }

        if (c == '(')
        {
            _pos++;
            long v = ParseExpr();
            SkipWs();
            if (_pos < _text.Length && _text[_pos] == ')') _pos++;
            else throw new FormatException("Missing ')' in CPT expression.");
            return v;
        }

        if (char.IsDigit(c) || c == '.')
        {
            int start = _pos;
            while (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] == '.')) _pos++;
            string num = _text[start.._pos];
            if (!double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                throw new FormatException($"Bad number '{num}' in CPT expression.");
            return (long)d;
        }

        if (char.IsLetter(c) || c == '#')
        {
            int start = _pos;
            while (_pos < _text.Length && (char.IsLetterOrDigit(_text[_pos]) || _text[_pos] == ':' || _text[_pos] == '/' || _text[_pos] == '#' || _text[_pos] == '.'))
                _pos++;
            string token = _text[start.._pos];
            return _resolveWord(token);
        }

        throw new FormatException($"Unexpected character '{c}' at position {_pos + 1} in CPT expression.");
    }

    private void SkipWs()
    {
        while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos])) _pos++;
    }

    private bool Match(char c)
    {
        SkipWs();
        if (_pos < _text.Length && _text[_pos] == c) { _pos++; return true; }
        return false;
    }
}