using AloneVpn.Ipc;

namespace AloneVpn.Tests;

public class ReleaseNotesTests
{
    private static string[] Lines(IEnumerable<NoteLine> lines) =>
        lines.Select(l => $"{l.Kind}: {l.Text}").ToArray();

    [Fact]
    public void Headings_bullets_and_paragraphs_become_plain_lines()
    {
        var notes = ReleaseNotes.Parse("0.3.0", """
            Kısa bir tanıtım.

            ## Yenilikler
            - Birinci
            * İkinci

            ---
            ### Düzeltmeler
            + Üçüncü
            """);

        Assert.Equal(
        [
            "Paragraph: Kısa bir tanıtım.", "Heading: Yenilikler", "Bullet: Birinci", "Bullet: İkinci",
            "Heading: Düzeltmeler", "Bullet: Üçüncü",
        ], Lines(notes.Changes));
        Assert.False(notes.NeedsServerChange);
        Assert.Empty(notes.ServerSteps);
    }

    [Theory]
    [InlineData("## Sunucu tarafı")]
    [InlineData("## Sunucuda yapılacaklar")]
    [InlineData("# SUNUCU")]
    [InlineData("### Server side")]
    [InlineData("## **Sunucu tarafı**")]
    public void What_stands_under_a_server_heading_is_kept_apart(string heading)
    {
        var notes = ReleaseNotes.Parse("0.3.0", $"""
            ## Yenilikler
            - Yeni şifreleme
            {heading}
            Sunucuda OpenVPN 2.6 gerekir.
            - Sürümü kontrol edin
            ## Düzeltmeler
            - Küçük bir düzeltme
            """);

        Assert.True(notes.NeedsServerChange);
        Assert.Equal(["Paragraph: Sunucuda OpenVPN 2.6 gerekir.", "Bullet: Sürümü kontrol edin"], Lines(notes.ServerSteps));
        Assert.Equal(
            ["Heading: Yenilikler", "Bullet: Yeni şifreleme", "Heading: Düzeltmeler", "Bullet: Küçük bir düzeltme"],
            Lines(notes.Changes));
    }

    [Fact]
    public void A_server_heading_with_nothing_under_it_asks_for_nothing()
    {
        var notes = ReleaseNotes.Parse("0.3.0", "## Yenilikler\n- Bir şey\n## Sunucu tarafı\n\n");

        Assert.False(notes.NeedsServerChange);
    }

    [Fact]
    public void Markdown_that_would_show_as_stray_characters_is_dropped()
    {
        var notes = ReleaseNotes.Parse("0.3.0",
            "- **Kalın** ve `kod` ile [bağlantı](https://example.net/x) ve ![resim](https://example.net/y.png)\r\n");

        Assert.Equal(["Bullet: Kalın ve kod ile bağlantı ve resim"], Lines(notes.Changes));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("\n\n   \n")]
    [InlineData("##\n-\n")]
    public void An_empty_description_gives_no_lines(string? markdown)
    {
        var notes = ReleaseNotes.Parse("0.3.0", markdown);

        Assert.Empty(notes.Changes);
        Assert.Empty(notes.ServerSteps);
    }

    [Fact]
    public void An_oversized_description_is_cut_down()
    {
        var notes = ReleaseNotes.Parse("0.3.0",
            string.Join("\n", Enumerable.Range(0, 5000).Select(i => $"- satır {i}")) + "\n" + new string('x', 5000));

        Assert.InRange(notes.Changes.Count, 1, 80);
        Assert.All(notes.Changes, line => Assert.InRange(line.Text.Length, 1, 601));
    }
}
