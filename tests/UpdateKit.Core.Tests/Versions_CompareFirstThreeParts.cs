namespace UpdateKit.Tests;

public class Versions_CompareFirstThreeParts
{
    [Theory]
    [InlineData("1.2.3", "1.2.2")]
    [InlineData("1.3.0", "1.2.9")]
    [InlineData("2.0.0", "1.9.9")]
    [InlineData("1.10.0", "1.9.0")]
    public void Newer_IsGreater(string left, string right)
    {
        var newer = AppVersion.Parse(left);
        var older = AppVersion.Parse(right);
        Assert.True(newer.IsNewerThan(older));
        Assert.True(newer > older);
        Assert.True(older < newer);
        Assert.False(older.IsNewerThan(newer));
    }

    [Theory]
    [InlineData("1.2.3", "1.2.3")]
    [InlineData("1.2.3", "1.2.3b")]
    [InlineData("1.2.3b", "v1.2.3")]
    [InlineData("01.02.03", "1.2.3")]
    public void EqualOrBeta_ComparesEqual(string left, string right)
    {
        var a = AppVersion.Parse(left);
        var b = AppVersion.Parse(right);
        Assert.Equal(0, a.CompareTo(b));
        Assert.False(a.IsNewerThan(b));
        Assert.False(b.IsNewerThan(a));
        Assert.True(a <= b);
        Assert.True(a >= b);
    }

    [Theory]
    [InlineData("1.2.3", false, "1.2.3")]
    [InlineData("v1.2.3", false, "1.2.3")]
    [InlineData("V1.2.3b", true, "1.2.3b")]
    [InlineData("  v1.2.3b  ", true, "1.2.3b")]
    [InlineData("\uFEFF1.2.3", false, "1.2.3")]
    [InlineData("\uFEFF  v2.0.1b", true, "2.0.1b")]
    [InlineData("1.2.3 ", false, "1.2.3")]
    public void Parse_ToleratesBomWhitespaceAndLeadingV(string text, bool beta, string printed)
    {
        Assert.True(AppVersion.TryParse(text, out var version));
        Assert.Equal(beta, version.Beta);
        Assert.Equal(printed, version.ToString());
        Assert.Equal("v" + printed, version.PermanentTag);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("v")]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("1.2.3b2")]
    [InlineData("1.2.3B")]
    [InlineData("nope")]
    [InlineData("-1.2.3")]
    [InlineData("1.2.3beta")]
    [InlineData("01.2")]
    [InlineData("v1.2.3b extra")]
    public void InvalidInput_Fails(string? text)
    {
        Assert.False(AppVersion.TryParse(text, out _));
        if (text is not null)
        {
            Assert.Throws<FormatException>(() => AppVersion.Parse(text));
        }
    }

    [Fact]
    public void Flags_Line2KeysInEitherOrder_UnknownAndInvalidMinIgnored()
    {
        Assert.True(VersionText.TryParse("2.0.0\nwhatsnew=1 min=1.2.0 extra=no\n9.9.9\n", out var first));
        Assert.NotNull(first);
        Assert.Equal(AppVersion.Parse("2.0.0"), first!.Version);
        Assert.True(first.WhatsNew);
        Assert.Equal(AppVersion.Parse("1.2.0"), first.Minimum);

        Assert.True(VersionText.TryParse("2.0.0b\r\nmin=1.4.0 whatsnew=1\r\n", out var second));
        Assert.NotNull(second);
        Assert.True(second!.Version.Beta);
        Assert.True(second.WhatsNew);
        Assert.Equal(AppVersion.Parse("1.4.0"), second.Minimum);

        Assert.True(VersionText.TryParse("1.0.0\nmin=nope whatsnew=0 foo=bar\n", out var ignored));
        Assert.NotNull(ignored);
        Assert.False(ignored!.WhatsNew);
        Assert.Null(ignored.Minimum);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("\nwhatsnew=1")]
    [InlineData("not-a-version\nwhatsnew=1")]
    [InlineData("1.2\nmin=1.0.0")]
    public void InvalidLine1_IsAFailedParse(string? text)
    {
        Assert.False(VersionText.TryParse(text, out _));
    }

    [Fact]
    public void OfferOnlyWhenStrictlyNewer()
    {
        var running = AppVersion.Parse("1.2.3");
        var sameBeta = Evaluate("1.2.3b\nwhatsnew=1");
        Assert.Equal(EvaluationStatus.NoUpdate, sameBeta.Status);

        var equal = Evaluate("1.2.3");
        Assert.Equal(EvaluationStatus.NoUpdate, equal.Status);

        var older = Evaluate("1.2.2");
        Assert.Equal(EvaluationStatus.NoUpdate, older.Status);

        var newer = Evaluate("1.2.4\nwhatsnew=1 min=1.2.4");
        Assert.Equal(EvaluationStatus.Offer, newer.Status);
        Assert.Equal(AppVersion.Parse("1.2.4"), newer.Version);
        Assert.True(newer.HasWhatsNew);
        Assert.True(newer.Mandatory);
        Assert.False(newer.UsePermanentTag);

        EvaluationResult Evaluate(string versionTxt) => UpdateEvaluator.Evaluate(
            running,
            versionTxt,
            manifestBytes: null,
            sig: null,
            state: new UpdateState(),
            now: new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero),
            app: "BatchMuxer",
            channel: UpdateChannel.Stable);
    }
}
