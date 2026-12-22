using TraceFold.Media.Application.Reading;
using Xunit;

namespace TraceFold.Media.Application.Tests.Reading;

public sealed class EBookReaderBookmarkSelectionRulesTests
{
    [Fact]
    public void Digest_distinguishes_duplicate_text_at_different_offsets()
    {
        const string text =
            "prefix one target value suffix; prefix two target value suffix";
        int first = text.IndexOf("target value", StringComparison.Ordinal);
        int second = text.IndexOf(
            "target value",
            first + 1,
            StringComparison.Ordinal);

        Assert.True(EBookReaderBookmarkSelectionRules.TryCreate(
            text,
            first,
            "target value".Length,
            out EBookReaderBookmarkSelection? firstSelection));
        Assert.True(EBookReaderBookmarkSelectionRules.TryCreate(
            text,
            second,
            "target value".Length,
            out EBookReaderBookmarkSelection? secondSelection));
        Assert.NotNull(firstSelection);
        Assert.NotNull(secondSelection);
        Assert.NotEqual(firstSelection.Digest, secondSelection.Digest);
    }

    [Fact]
    public void Match_rejects_changed_context_and_split_surrogate_boundaries()
    {
        const string text = "left repeat right";
        Assert.True(EBookReaderBookmarkSelectionRules.TryCreate(
            text,
            text.IndexOf("repeat", StringComparison.Ordinal),
            "repeat".Length,
            out EBookReaderBookmarkSelection? selection));
        Assert.NotNull(selection);
        Assert.True(EBookReaderBookmarkSelectionRules.Matches(
            text,
            selection));
        Assert.False(EBookReaderBookmarkSelectionRules.Matches(
            "left REPEAT right",
            selection));
        Assert.False(EBookReaderBookmarkSelectionRules.Matches(
            "left changed right",
            selection));

        const string emoji = "A🙂B";
        Assert.False(EBookReaderBookmarkSelectionRules.TryCreate(
            emoji,
            2,
            1,
            out _));
        Assert.False(EBookReaderBookmarkSelectionRules.TryCreate(
            emoji,
            1,
            1,
            out _));
        Assert.True(EBookReaderBookmarkSelectionRules.TryCreate(
            emoji,
            1,
            2,
            out _));
    }

    [Fact]
    public void Whitespace_only_range_is_not_a_stable_bookmark_selection()
    {
        Assert.False(EBookReaderBookmarkSelectionRules.TryCreate(
            "left\nright",
            4,
            1,
            out _));
    }
}
