using System.Security.Cryptography;

namespace Obliterator.Core;

/// <summary>One overwrite pass. A null pattern means cryptographically random data.</summary>
public sealed class WipePass
{
    public byte[]? Pattern { get; }
    public bool IsRandom => Pattern is null;

    private WipePass(byte[]? pattern) => Pattern = pattern;

    public static WipePass Random() => new(null);
    public static WipePass Bytes(params byte[] pattern)
    {
        if (pattern.Length == 0) throw new ArgumentException("Pattern must not be empty", nameof(pattern));
        return new WipePass(pattern);
    }

    public bool IsZero => Pattern is { Length: 1 } p && p[0] == 0;

    public override string ToString() =>
        IsRandom ? "random" : string.Join(' ', Pattern!.Select(b => $"0x{b:X2}"));
}

/// <summary>
/// An erasure standard, exposed as a "level" (1 = quickest, 6 = most passes). Pass sequences
/// follow the published standards as implemented by GNU shred, Eraser, BleachBit and VeraCrypt.
/// </summary>
public sealed class WipeMethod
{
    private readonly Func<IReadOnlyList<WipePass>> _factory;

    public string Id { get; }
    public int Level { get; }
    public string LevelName { get; }
    public string Name { get; }
    public string ShortName { get; }
    public string Description { get; }
    /// <summary>Roughly what it protects against, in plain words.</summary>
    public string Protects { get; }
    /// <summary>Equivalent mode in well-known tools (VeraCrypt, shred, …).</summary>
    public string Equivalent { get; }
    public int PassCount { get; }

    internal WipeMethod(string id, int level, string levelName, string name, string shortName, string description,
        string protects, string equivalent, int passCount, Func<IReadOnlyList<WipePass>> factory)
    {
        Id = id; Level = level; LevelName = levelName; Name = name; ShortName = shortName; Description = description;
        Protects = protects; Equivalent = equivalent; PassCount = passCount; _factory = factory;
    }

    /// <summary>Returns the passes for one file. Methods with random elements are regenerated every call.</summary>
    public IReadOnlyList<WipePass> CreatePasses() => _factory();

    public override string ToString() => Name;
}

public static class WipeMethods
{
    public static readonly WipeMethod Zero = new(
        "zero", 1, "Quick", "Zero fill", "1 pass",
        "Overwrites everything with zeros once. Fastest option.",
        "Undelete and file-recovery apps (Recuva, PhotoRec, TestDisk).",
        "shred -n0 -z · Windows cipher /w (first pass)",
        1, () => [WipePass.Bytes(0x00)]);

    public static readonly WipeMethod Nist = new(
        "nist", 2, "Standard", "NIST 800-88 Clear", "1 pass",
        "One pass of cryptographically random data. The modern standard for hard drives.",
        "Recovery software and forensic lab tools on any HDD built this century.",
        "VeraCrypt “1-pass (Random data)” · shred -n1",
        1, () => [WipePass.Random()]);

    public static readonly WipeMethod RandomZero = new(
        "randzero", 3, "Discreet", "Random + zero", "2 passes",
        "Random data, then a final pass of zeros, so the space looks like it never held anything.",
        "Same as Standard, and also hides that a shredder was used.",
        "shred -n1 -z",
        2, () => [WipePass.Random(), WipePass.Bytes(0x00)]);

    public static readonly WipeMethod Dod3 = new(
        "dod3", 4, "Strong", "DoD 5220.22-M (E)", "3 passes",
        "Zeros, ones, then random data. The classic US Department of Defense sequence.",
        "Everything above, with a margin for old or unusual drives.",
        "VeraCrypt “3-pass (US DoD 5220.22-M)” · Eraser DoD (E)",
        3, () => [WipePass.Bytes(0x00), WipePass.Bytes(0xFF), WipePass.Random()]);

    public static readonly WipeMethod Dod7 = new(
        "dod7", 5, "Paranoid", "DoD 5220.22-M (ECE)", "7 passes",
        "Two DoD sequences (a character, its complement, random data) around a pass of one more random character.",
        "Everything above. Mostly about meeting a policy. On today's drives it adds time, not much security.",
        "VeraCrypt “7-pass (US DoD 5220.22-M (ECE))” · Eraser DoD (ECE)",
        7, CreateDodEce);

    public static readonly WipeMethod Schneier = new(
        "schneier", 5, "Paranoid", "Bruce Schneier", "7 passes",
        "Ones, zeros, then five random passes, from Applied Cryptography.",
        "Everything above. Popular with people who want lots of random passes.",
        "Eraser Schneier 7-pass",
        7, () => [WipePass.Bytes(0xFF), WipePass.Bytes(0x00),
                  WipePass.Random(), WipePass.Random(), WipePass.Random(), WipePass.Random(), WipePass.Random()]);

    public static readonly WipeMethod Gutmann = new(
        "gutmann", 6, "Maximum", "Peter Gutmann", "35 passes",
        "4 random, 27 shuffled magnetic-encoding patterns, 4 random. About 35× slower than Standard.",
        "Designed for 1990s MFM/RLL drives. Overkill today, but the most passes there are.",
        "VeraCrypt “35-pass (Gutmann)” · Eraser Gutmann",
        35, CreateGutmann);

    public static IReadOnlyList<WipeMethod> All { get; } = [Zero, Nist, RandomZero, Dod3, Dod7, Schneier, Gutmann];

    public static WipeMethod Default => Nist;

    public static WipeMethod FromId(string? id) =>
        All.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Default;

    /// <summary>The passes actually written: the method's passes plus an optional final zero pass.</summary>
    public static IReadOnlyList<WipePass> PassesFor(WipeMethod method, bool zeroFinish)
    {
        var passes = method.CreatePasses();
        if (!zeroFinish || passes[^1].IsZero) return passes;
        return [.. passes, WipePass.Bytes(0x00)];
    }

    public static int PassCountFor(WipeMethod method, bool zeroFinish) =>
        method.PassCount + (zeroFinish && method != Zero && method != RandomZero ? 1 : 0);

    /// <summary>The 27 deterministic Gutmann patterns (passes 5–31), in canonical order.</summary>
    internal static readonly byte[][] GutmannPatterns = BuildGutmannPatterns();

    private static byte[][] BuildGutmannPatterns()
    {
        var list = new List<byte[]>
        {
            new byte[] { 0x55 },
            new byte[] { 0xAA },
            new byte[] { 0x92, 0x49, 0x24 },
            new byte[] { 0x49, 0x24, 0x92 },
            new byte[] { 0x24, 0x92, 0x49 },
        };
        for (int i = 0; i < 16; i++) list.Add([(byte)(i * 0x11)]);
        list.Add([0x92, 0x49, 0x24]);
        list.Add([0x49, 0x24, 0x92]);
        list.Add([0x24, 0x92, 0x49]);
        list.Add([0x6D, 0xB6, 0xDB]);
        list.Add([0xB6, 0xDB, 0x6D]);
        list.Add([0xDB, 0x6D, 0xB6]);
        return list.ToArray();
    }

    private static IReadOnlyList<WipePass> CreateGutmann()
    {
        // Gutmann recommends running the fixed passes in a random order (Fisher–Yates shuffle).
        var fixedPasses = GutmannPatterns.Select(p => WipePass.Bytes(p)).ToArray();
        for (int i = fixedPasses.Length - 1; i > 0; i--)
        {
            int j = RandomNumberGenerator.GetInt32(i + 1);
            (fixedPasses[i], fixedPasses[j]) = (fixedPasses[j], fixedPasses[i]);
        }
        var passes = new List<WipePass>(35);
        for (int i = 0; i < 4; i++) passes.Add(WipePass.Random());
        passes.AddRange(fixedPasses);
        for (int i = 0; i < 4; i++) passes.Add(WipePass.Random());
        return passes;
    }

    private static IReadOnlyList<WipePass> CreateDodEce()
    {
        // DoD 5220.22-M ECE: (char, complement, random) + char + (char, complement, random), as in Eraser/VeraCrypt;
        // each "char" is a different randomly chosen byte.
        byte b1 = (byte)RandomNumberGenerator.GetInt32(256);
        byte b2 = (byte)RandomNumberGenerator.GetInt32(256);
        byte b3 = (byte)RandomNumberGenerator.GetInt32(256);
        return
        [
            WipePass.Bytes(b1), WipePass.Bytes((byte)~b1), WipePass.Random(),
            WipePass.Bytes(b2),
            WipePass.Bytes(b3), WipePass.Bytes((byte)~b3), WipePass.Random(),
        ];
    }
}
