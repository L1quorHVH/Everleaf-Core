using System.Collections.Immutable;
using System.Text;
using DiffPlex;

namespace Everleaf.Core.Domain;

public sealed record DiffRun(string Text, bool Changed);
public sealed record TextDifference(ImmutableArray<DiffRun> Before, ImmutableArray<DiffRun> After)
{
    public static TextDifference Compare(string before, string after)
    {
        var diff = new Differ().CreateDiffs(before, after, false, false, new ManuscriptChunker());
        var removed = new bool[diff.PiecesOld.Count];
        var added = new bool[diff.PiecesNew.Count];
        foreach (var block in diff.DiffBlocks)
        {
            Array.Fill(removed, true, block.DeleteStartA, block.DeleteCountA);
            Array.Fill(added, true, block.InsertStartB, block.InsertCountB);
        }
        return new(Runs(diff.PiecesOld, removed), Runs(diff.PiecesNew, added));
    }

    private static ImmutableArray<DiffRun> Runs(IReadOnlyList<string> pieces, bool[] changed)
    {
        var result = ImmutableArray.CreateBuilder<DiffRun>();
        var text = new StringBuilder();
        for (var i = 0; i < pieces.Count; i++)
        {
            if (i > 0 && changed[i] != changed[i - 1])
            {
                result.Add(new(text.ToString(), changed[i - 1]));
                text.Clear();
            }
            text.Append(pieces[i]);
        }
        if (pieces.Count > 0) result.Add(new(text.ToString(), changed[^1]));
        return result.ToImmutable();
    }

    private sealed class ManuscriptChunker : IChunker
    {
        public IReadOnlyList<string> Chunk(string text)
        {
            var pieces = new List<string>();
            var word = new StringBuilder();
            foreach (var rune in text.EnumerateRunes())
            {
                if (rune.IsAscii && char.IsAsciiLetterOrDigit((char)rune.Value))
                {
                    word.Append((char)rune.Value);
                    continue;
                }
                if (word.Length > 0) { pieces.Add(word.ToString()); word.Clear(); }
                pieces.Add(rune.ToString());
            }
            if (word.Length > 0) pieces.Add(word.ToString());
            return pieces.ToArray();
        }
    }
}
