using Jellyfin.Plugin.StreamHub.Providers.Consumet;
using Xunit;

namespace Jellyfin.Plugin.StreamHub.Tests;

public class SpecialsAndNfoTests
{
    [Fact]
    public void CollapseDuplicateSpecialStrms_DropsLocalAndSameIdDuplicates()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "sh-sp-" + Guid.NewGuid().ToString("N"));
        try
        {
            var sp = Path.Combine(tmp, "Black Clover", "Season 00");
            Directory.CreateDirectory(sp);
            File.WriteAllText(Path.Combine(sp, "Black Clover - S00E11 - Black Clover - Sword of the Wizard King.mkv"), "vid");
            File.WriteAllText(Path.Combine(sp, "Black Clover - S00E02 - Black Clover: Sword of the Wizard King.strm"), "http://127.0.0.1:8096/AnimeKai/Stream/consumet/hianime/30867.mkv");
            File.WriteAllText(Path.Combine(sp, "Black Clover - S00E03 - Black Clover: Sword of the Wizard King.strm"), "http://127.0.0.1:8096/AnimeKai/ConsumetHls/hianime/30867/master.m3u8");
            File.WriteAllText(Path.Combine(sp, "Black Clover - S00E01 - Complete Movie.strm"), "http://127.0.0.1:8096/AnimeKai/ConsumetHls/hianime/44944/master.m3u8");

            var removed = ConsumetLibraryHygieneHelper.CollapseDuplicateSpecialStrms(sp, "Black Clover");
            Assert.Equal(2, removed);
            Assert.Single(Directory.GetFiles(sp, "*.strm"));
        }
        finally { if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true); }
    }

    [Fact]
    public void RepairStubEpisodeNfos_And_RemoveOrphanSidecars_Work()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "sh-nfo-" + Guid.NewGuid().ToString("N"));
        try
        {
            var s2 = Path.Combine(tmp, "Black Clover", "Season 02");
            Directory.CreateDirectory(s2);
            var stem = "Black Clover (2017) - S02E04 - 174 - Day of Atonement [HDTV-1080p]";
            File.WriteAllText(Path.Combine(s2, stem + ".mkv"), "vid");
            File.WriteAllText(Path.Combine(s2, stem + ".nfo"), "<episodedetails><lockdata>true</lockdata><title>Black Clover</title></episodedetails>");
            File.WriteAllText(Path.Combine(s2, "Orphan.S02E01.nfo"), "<episodedetails><title>Orphan</title></episodedetails>");
            File.WriteAllText(Path.Combine(s2, "season.nfo"), "<season></season>");

            Assert.Equal(1, ConsumetLibraryHygieneHelper.RepairStubEpisodeNfos(new[] { tmp }));
            var repaired = File.ReadAllText(Path.Combine(s2, stem + ".nfo"));
            Assert.Contains("<season>2</season>", repaired);
            Assert.Contains("<episode>4</episode>", repaired);
            Assert.Contains("<title>Day of Atonement</title>", repaired);
            Assert.Contains("<lockdata>false</lockdata>", repaired);

            Assert.Equal(1, ConsumetLibraryHygieneHelper.RemoveOrphanEpisodeSidecars(new[] { tmp }));
            Assert.False(File.Exists(Path.Combine(s2, "Orphan.S02E01.nfo")));
            Assert.True(File.Exists(Path.Combine(s2, "season.nfo")));
        }
        finally { if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true); }
    }
}
