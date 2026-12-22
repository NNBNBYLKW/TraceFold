using TraceFold.Media.Desktop.Reading;
using Xunit;

namespace TraceFold.Media.Desktop.Tests.Reading;

public sealed class EBookTextSelectionMapperTests
{
    [Fact]
    public void Maps_second_duplicate_across_LF_and_CRLF_by_position()
    {
        const string published =
            "第1段 同词\r\n第2段 同词 第二次\r\n第3段";
        const string displayed =
            "第1段 同词\n第2段 同词 第二次\n第3段";
        int displayedSecond = displayed.IndexOf(
            "同词",
            displayed.IndexOf("同词", StringComparison.Ordinal) + 1,
            StringComparison.Ordinal);
        int publishedSecond = published.IndexOf(
            "同词",
            published.IndexOf("同词", StringComparison.Ordinal) + 1,
            StringComparison.Ordinal);

        Assert.True(EBookTextSelectionMapper.TryMapVerifiedSelection(
            displayed,
            displayedSecond,
            2,
            "同词",
            published,
            out int mappedStart,
            out int mappedLength));
        Assert.Equal(publishedSecond, mappedStart);
        Assert.Equal(2, mappedLength);
    }

    [Fact]
    public void Reverse_mapping_handles_canonical_LF_to_displayed_CRLF()
    {
        const string canonical = "第一行\n第二行";
        const string displayed = "第一行\r\n第二行";
        int canonicalStart = canonical.IndexOf('第', 3);
        Assert.True(EBookTextSelectionMapper.TryMapRange(
            canonical,
            canonicalStart,
            3,
            displayed,
            out int displayedStart,
            out int displayedLength));
        Assert.Equal(displayed.IndexOf("第二行", StringComparison.Ordinal),
            displayedStart);
        Assert.Equal(3, displayedLength);
    }

    [Fact]
    public void Rejects_non_newline_drift_and_wrong_selected_text()
    {
        const string published = "alpha\r\nbeta";
        const string displayed = "alpha\nbeta";
        int betaStart = displayed.IndexOf("beta", StringComparison.Ordinal);

        Assert.True(EBookTextSelectionMapper.TryMapVerifiedSelection(
            displayed,
            betaStart,
            "beta".Length,
            "beta",
            published,
            out _,
            out _));
        Assert.False(EBookTextSelectionMapper.TryMapVerifiedSelection(
            displayed,
            betaStart,
            "beta".Length,
            "BETA",
            published,
            out _,
            out _));
        Assert.False(EBookTextSelectionMapper.TryMapVerifiedSelection(
            displayed,
            betaStart,
            "beta".Length,
            "beta",
            "alpha\r\nBETA",
            out _,
            out _));
    }

    [Fact]
    public void Rejects_boundaries_inside_CRLF()
    {
        const string published = "a\r\nb";
        const string displayed = "a\nb";

        Assert.False(EBookTextSelectionMapper.TryMapRange(
            published,
            2,
            1,
            displayed,
            out _,
            out _));
        Assert.False(EBookTextSelectionMapper.TryMapRange(
            published,
            1,
            1,
            displayed,
            out _,
            out _));
    }
}
