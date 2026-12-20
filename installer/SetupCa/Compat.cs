// The detection sources linked from BkCad.TunnelHost and BkCad.Tunnel are written for net10.0;
// these are the few compile-time types the net48 custom action host is missing.

namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit
    {
    }
}

namespace System
{
    internal readonly struct Index : IEquatable<Index>
    {
        private readonly int _value;

        public Index(int value, bool fromEnd = false)
        {
            if (value < 0)
                throw new ArgumentOutOfRangeException(nameof(value));
            _value = fromEnd ? ~value : value;
        }

        private Index(int value) => _value = value;

        public static Index Start => new(0);

        public static Index End => new(~0);

        public int Value => _value < 0 ? ~_value : _value;

        public bool IsFromEnd => _value < 0;

        public static implicit operator Index(int value) => FromStart(value);

        public static Index FromStart(int value) => new(value);

        public static Index FromEnd(int value) => new(~value);

        public int GetOffset(int length)
        {
            int offset = _value;
            if (IsFromEnd)
                offset += length + 1;
            return offset;
        }

        public bool Equals(Index other) => _value == other._value;

        public override bool Equals(object? value) => value is Index index && _value == index._value;

        public override int GetHashCode() => _value;

        public static bool operator ==(Index left, Index right) => left.Equals(right);

        public static bool operator !=(Index left, Index right) => !left.Equals(right);

        public override string ToString() => IsFromEnd ? "^" + Value.ToString() : Value.ToString();
    }

    internal readonly struct Range : IEquatable<Range>
    {
        public Range(Index start, Index end)
        {
            Start = start;
            End = end;
        }

        public Index Start { get; }

        public Index End { get; }

        public static Range All => new(Index.Start, Index.End);

        public static Range StartAt(Index start) => new(start, Index.End);

        public static Range EndAt(Index end) => new(Index.Start, end);

        public (int Offset, int Length) GetOffsetAndLength(int length)
        {
            int start = Start.GetOffset(length);
            int end = End.GetOffset(length);
            if ((uint)end > (uint)length || (uint)start > (uint)end)
                throw new ArgumentOutOfRangeException(nameof(length));
            return (start, end - start);
        }

        public bool Equals(Range other) => Start.Equals(other.Start) && End.Equals(other.End);

        public override bool Equals(object? value) => value is Range other && Equals(other);

        public override int GetHashCode() => unchecked(Start.GetHashCode() * 397 ^ End.GetHashCode());

        public override string ToString() => Start + ".." + End;
    }
}
