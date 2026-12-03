using Microsoft.Data.Sqlite;
using Onda.Services;
using Xunit;

namespace Onda.Tests;

public sealed class ReleaseCatalogTests
{
    private const string LatestJson = """
        {
          "tag_name": "v0.1.22",
          "html_url": "https://github.com/raiancollyn/ondaDesktop/releases/tag/v0.1.22",
          "published_at": "2026-11-20T12:00:00Z",
          "assets": [
            {
              "name": "Onda-Setup-0.1.22.exe",
              "size": 150671104,
              "browser_download_url": "https://example.test/Onda-Setup-0.1.22.exe"
            },
            {
              "name": "latest.yml",
              "size": 312,
              "browser_download_url": "https://example.test/latest.yml"
            },
            {
              "name": "SHA256SUMS.txt",
              "size": 82,
              "browser_download_url": "https://example.test/SHA256SUMS.txt"
            }
          ]
        }
        """;

    [Fact]
    public void ParseRelease_ReadsTheDesktopInstallerAndHelperAssets()
    {
        var release = ReleaseCatalog.ParseRelease("desktop", LatestJson, out var checksums, out var latestYml);

        Assert.NotNull(release);
        Assert.Equal("v0.1.22", release.Version);
        Assert.Equal("Onda-Setup-0.1.22.exe", release.FileName);
        Assert.Equal(150671104, release.Size);
        Assert.Equal("https://example.test/Onda-Setup-0.1.22.exe", release.DownloadUrl);
        Assert.NotNull(release.PublishedAt);
        Assert.Equal("SHA256SUMS.txt", checksums?.Name);
        Assert.Equal("latest.yml", latestYml?.Name);
    }

    [Fact]
    public void ParseRelease_PicksTheApkOnAndroid()
    {
        const string json = """
            {
              "tag_name": "v0.2.19",
              "html_url": "https://github.com/raiancollyn/ondaMobile/releases/tag/v0.2.19",
              "assets": [
                { "name": "notes.txt", "size": 10, "browser_download_url": "https://example.test/notes.txt" },
                { "name": "Onda-Android-v0.2.19.apk", "size": 39559916, "browser_download_url": "https://example.test/app.apk" }
              ]
            }
            """;

        var release = ReleaseCatalog.ParseRelease("android", json, out _, out _);

        Assert.NotNull(release);
        Assert.Equal("Onda-Android-v0.2.19.apk", release.FileName);
        Assert.Equal("https://example.test/app.apk", release.DownloadUrl);
    }

    [Fact]
    public void ParseSha256_MatchesThePublishedFile()
    {
        const string fileName = "Onda-Setup-0.1.22.exe";
        const string content = """
            d7a8fbb307d7809469ca9abcb0082e4f8d5651e46d3cdb762d02d0bf37c9e592  Onda-Setup-0.1.22.exe
            """;

        var hash = ReleaseCatalog.ParseSha256(content, fileName);

        Assert.Equal("d7a8fbb307d7809469ca9abcb0082e4f8d5651e46d3cdb762d02d0bf37c9e592", hash);
    }

    [Fact]
    public void ParseSha256_IgnoresOtherFilesAndMissingNames()
    {
        const string content = """
            aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  outra-coisa.zip
            sem-formato
            """;

        Assert.Null(ReleaseCatalog.ParseSha256(content, "Onda-Setup-0.1.22.exe"));
    }

    [Fact]
    public void ParseSha512_ConvertsBase64ToHex()
    {
        // "abc" em Base64; o electron-builder publica o sha512 assim.
        Assert.Equal("616263", ReleaseCatalog.ParseSha512("files:\n  - sha512: YWJj\n"));
        Assert.Null(ReleaseCatalog.ParseSha512("version: 1.0.0\n"));
    }

    [Fact]
    public void CreateBackup_WritesAReadableSnapshotAndPrunesOldCopies()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "onda-backup-tests",
            Guid.NewGuid().ToString("N"));

        try
        {
            using var context = new OndaTestContext();

            var first = context.Store.CreateBackup(directory, retention: 2);
            Assert.True(File.Exists(first));

            using (var connection = new SqliteConnection($"Data Source={first};Mode=ReadOnly"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM rooms;";
                Assert.NotNull(command.ExecuteScalar());
            }

            Thread.Sleep(15);
            context.Store.CreateBackup(directory, retention: 2);
            Thread.Sleep(15);
            context.Store.CreateBackup(directory, retention: 2);

            Assert.Equal(2, Directory.GetFiles(directory, "onda-*.db").Length);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch
            {
                // Diretório temporário descartável.
            }
        }
    }
}
