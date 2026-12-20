using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.CodeAnalysis.Text;

/// <summary>
/// Computes stable 64-bit checksums for Roslyn <see cref="SourceText"/>.
/// </summary>
public static class SourceTextHash64
{
    const ulong Prime1 = 0x9E3779B185EBCA87UL;
    const ulong Prime2 = 0xC2B2AE3D27D4EB4FUL;

    [ThreadStatic] static char[]? charsBuffer;

    /// <summary>
    /// Calculates a 64-bit checksum for the text contents with xxHash64 rounds, which also tell apart texts whose
    /// characters differ only in order.
    /// </summary>
    /// <param name="text">Source text to hash.</param>
    /// <returns>A stable checksum for <paramref name="text"/>.</returns>
    public static ulong CalculateChecksum64(this SourceText text)
        => text.CalculateChecksum64(new(0, text.Length));

    /// <summary>Calculates the checksum of a text that holds only the characters in <paramref name="span"/>.</summary>
    public static ulong CalculateChecksum64(this SourceText text, TextSpan span)
    {
        var buffer = charsBuffer ??= new char[8192];
        ulong a = Prime1, b = Prime2, c = 0, d = (ulong)span.Length;
        for (int offset = span.Start; offset < span.End; offset += buffer.Length)
        {
            var chunk = buffer.AsSpan(0, Math.Min(buffer.Length, span.End - offset));
            text.CopyTo(offset, buffer, 0, chunk.Length);
            foreach (var stripe in MemoryMarshal.Cast<char, Stripe>(chunk))
            {
                a = Round(a, stripe.A);
                b = Round(b, stripe.B);
                c = Round(c, stripe.C);
                d = Round(d, stripe.D);
            }

            foreach (char character in chunk.Slice(chunk.Length & ~15))
                a = Round(a, character);
        }

        return Finalize64(RotateLeft(a, 1) + RotateLeft(b, 7) + RotateLeft(c, 12) + RotateLeft(d, 18));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)] // the JIT leaves the call in the loop over the last characters otherwise
    static ulong Round(ulong accumulator, ulong value)
        => RotateLeft(accumulator + value * Prime2, 31) * Prime1;

    static ulong RotateLeft(ulong value, int offset)
        => value << offset | value >> (64 - offset);

    static ulong Finalize64(ulong hash)
    {
        unchecked
        {
            hash ^= hash >> 33;
            hash *= 0xff51afd7ed558ccdUL;
            hash ^= hash >> 33;
            hash *= 0xc4ceb9fe1a85ec53UL;
            hash ^= hash >> 33;
            return hash;
        }
    }

    /// <summary>Sixteen characters, hashed in four independent lanes.</summary>
    readonly record struct Stripe(ulong A, ulong B, ulong C, ulong D);
}
