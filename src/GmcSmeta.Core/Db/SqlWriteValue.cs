namespace GmcSmeta.Core.Db;

/// <summary>
/// Frozen scalar evidence. No mutable JSON/dictionaries, culture conversion or silent CLR type coercion.
/// SQL adapters remain responsible for their documented column/null/normalization semantics.
/// </summary>
public sealed class SqlWriteValue : IEquatable<SqlWriteValue>
{
    public object? Value { get; }
    private SqlWriteValue(object? value) => Value = value;

    public static SqlWriteValue From(object? value)
    {
        if (value is double number && !double.IsFinite(number) || value is float single && !float.IsFinite(single))
            throw new ArgumentOutOfRangeException(nameof(value), "Non-finite SQL evidence is unsupported.");
        if (value is not (null or string or bool or byte or short or int or long or decimal or double or float or DateTime or DateTimeOffset or Guid))
            throw new ArgumentException("Expected an immutable supported SQL scalar; normalize explicitly in the adapter.", nameof(value));
        return new SqlWriteValue(value);
    }

    public bool Equals(SqlWriteValue? other) => other is not null && MatchesNative(other.Value);

    // Share exact scalar equality with transaction-local native readback.
    // The provider already returns a boxed scalar; do not allocate another
    // SqlWriteValue for every non-text field of a receipt.
    internal bool MatchesNative(object? other)
    {
        if (Value is null || other is null) return Value is null && other is null;
        if (Value.GetType() != other.GetType()) return false;
        return Value switch
        {
            double number => BitConverter.DoubleToInt64Bits(number) == BitConverter.DoubleToInt64Bits((double)other),
            float single => BitConverter.SingleToInt32Bits(single) == BitConverter.SingleToInt32Bits((float)other),
            DateTime date => date.ToBinary() == ((DateTime)other).ToBinary(),
            DateTimeOffset date => date.EqualsExact((DateTimeOffset)other),
            _ => Value.Equals(other)
        };
    }

    public override bool Equals(object? obj) => obj is SqlWriteValue scalar && Equals(scalar);
    public override int GetHashCode() => Value switch
    {
        null => 0,
        double number => HashCode.Combine(typeof(double), BitConverter.DoubleToInt64Bits(number)),
        float single => HashCode.Combine(typeof(float), BitConverter.SingleToInt32Bits(single)),
        DateTime date => HashCode.Combine(typeof(DateTime), date.ToBinary()),
        DateTimeOffset date => HashCode.Combine(typeof(DateTimeOffset), date.Ticks, date.Offset),
        _ => HashCode.Combine(Value.GetType(), Value)
    };
}
