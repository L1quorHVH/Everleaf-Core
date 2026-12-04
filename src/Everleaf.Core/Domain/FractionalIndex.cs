namespace Everleaf.Core.Domain;

/// <summary>
/// rocicorp/fractional-indexing v3.2.0 的 base62 C# 移植（CC0）。
/// 原算法、许可和对照夹具在 third_party/fractional-indexing；不使用浮点排序键。
/// </summary>
public static class FractionalIndex
{
    private const string Digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    private static readonly string Smallest = "A" + new string('0', 26);

    public static string Between(string? a, string? b)
    {
        if (a is not null) Validate(a);
        if (b is not null) Validate(b);
        if (a is not null && b is not null && string.CompareOrdinal(a, b) >= 0) throw new ArgumentException("排序边界必须递增。");
        if (a is null)
        {
            if (b is null) return "a0";
            var integer = IntegerPart(b);
            if (integer == Smallest) return integer + Midpoint("", b[integer.Length..]);
            if (string.CompareOrdinal(integer, b) < 0) return integer;
            return StepInteger(integer, -1) ?? throw new ArgumentException("无法生成更小的键。");
        }
        var ia = IntegerPart(a);
        var fa = a[ia.Length..];
        if (b is null) return StepInteger(ia, 1) ?? ia + Midpoint(fa, null);
        var ib = IntegerPart(b);
        if (ia == ib) return ia + Midpoint(fa, b[ib.Length..]);
        var next = StepInteger(ia, 1) ?? throw new ArgumentException("无法递增整数部分。");
        return string.CompareOrdinal(next, b) < 0 ? next : ia + Midpoint(fa, null);
    }

    public static void Validate(string key)
    {
        if (string.IsNullOrEmpty(key) || key == Smallest) throw new ArgumentException("无效排序键。");
        var integer = IntegerPart(key);
        if (key.Skip(1).Any(c => !Digits.Contains(c)) || key.Length > integer.Length && key[^1] == '0')
            throw new ArgumentException("无效排序键字符或尾零。");
    }

    private static string IntegerPart(string key)
    {
        var head = key[0];
        var length = head is >= 'a' and <= 'z' ? head - 'a' + 2 :
            head is >= 'A' and <= 'Z' ? 'Z' - head + 2 : throw new ArgumentException("无效排序键头。");
        return key.Length >= length ? key[..length] : throw new ArgumentException("排序键过短。");
    }

    private static string? StepInteger(string value, int direction)
    {
        var head = value[0];
        var digits = value[1..].ToCharArray().ToList();
        var carry = true;
        for (var i = digits.Count - 1; carry && i >= 0; i--)
        {
            var next = Digits.IndexOf(digits[i]) + direction;
            if (next == Digits.Length) digits[i] = Digits[0];
            else if (next == -1) digits[i] = Digits[^1];
            else { digits[i] = Digits[next]; carry = false; }
        }
        if (!carry) return head + new string(digits.ToArray());
        if (direction > 0)
        {
            if (head == 'Z') return "a0";
            if (head == 'z') return null;
            head++;
            if (head > 'a') digits.Add('0'); else digits.RemoveAt(digits.Count - 1);
        }
        else
        {
            if (head == 'a') return "Zz";
            if (head == 'A') return null;
            head--;
            if (head < 'Z') digits.Add('z'); else digits.RemoveAt(digits.Count - 1);
        }
        return head + new string(digits.ToArray());
    }

    private static string Midpoint(string a, string? b)
    {
        if (b is not null)
        {
            var common = 0;
            while (common < b.Length && (common < a.Length ? a[common] : '0') == b[common]) common++;
            if (common > 0) return b[..common] + Midpoint(a[Math.Min(common, a.Length)..], b[common..]);
        }
        var da = a.Length > 0 ? Digits.IndexOf(a[0]) : 0;
        var db = b is not null ? Digits.IndexOf(b[0]) : Digits.Length;
        if (db - da > 1) return Digits[(da + db + 1) / 2].ToString();
        if (b is { Length: > 1 }) return b[..1];
        return Digits[da] + Midpoint(a.Length > 0 ? a[1..] : "", null);
    }
}
