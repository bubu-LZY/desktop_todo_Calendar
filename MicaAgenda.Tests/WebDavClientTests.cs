using MicaAgenda.App.Models;
using MicaAgenda.App.Services;

namespace MicaAgenda.Tests;

/// <summary>WebDAV 备份客户端与导入逻辑的纯逻辑测试（不连真实服务器）。</summary>
public sealed class WebDavClientTests
{
    [Fact]
    public void BuildUrl_EncodesEachSegmentAndSkipsEmptyDirectory()
    {
        Assert.Equal("https://dav.example.com/dav/My%20Backup/%E6%97%A5%E5%8E%86/a.json",
            WebDavClient.BuildUrl("https://dav.example.com/dav/", "My Backup/日历", "a.json"));
        Assert.Equal("https://dav.example.com/dav/a.json",
            WebDavClient.BuildUrl("https://dav.example.com/dav/", "", "a.json"));
        Assert.Equal("https://dav.example.com/dav/MicaAgenda",
            WebDavClient.BuildUrl("https://dav.example.com/dav/", "/MicaAgenda/"));
        Assert.Equal(string.Empty, WebDavClient.BuildUrl("   ", "MicaAgenda", "a.json"));
    }

    [Theory]
    [InlineData("micaagenda-backup-2026-20261224-230000.json", true)]
    [InlineData("MicaAgenda-Backup-2026-20261224-230000.JSON", true)]
    [InlineData("notes.json", false)]
    [InlineData("micaagenda-backup-2026.json.bak", false)]
    [InlineData("", false)]
    public void IsBackupFileName_OnlyAcceptsOwnBackupFiles(string name, bool expected)
    {
        Assert.Equal(expected, WebDavClient.IsBackupFileName(name));
    }

    [Fact]
    public void ParsePropfind_HandlesDifferentNamespacePrefixesAndSortsNewestFirst()
    {
        const string xml = """
        <?xml version="1.0" encoding="utf-8"?>
        <D:multistatus xmlns:D="DAV:">
          <D:response>
            <D:href>/dav/MicaAgenda/</D:href>
            <D:propstat><D:prop><D:resourcetype><D:collection/></D:resourcetype></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat>
          </D:response>
          <D:response>
            <D:href>/dav/MicaAgenda/micaagenda-backup-2026-20261220-230000.json</D:href>
            <D:propstat><D:prop>
              <D:getcontentlength>1200</D:getcontentlength>
              <D:getlastmodified>Sun, 20 Dec 2026 15:00:00 GMT</D:getlastmodified>
            </D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat>
          </D:response>
          <D:response>
            <D:href>https://dav.example.com/dav/MicaAgenda/micaagenda-backup-2026-20261224-230000.json</D:href>
            <D:propstat><D:prop>
              <D:getcontentlength>2048</D:getcontentlength>
              <D:getlastmodified>Thu, 24 Dec 2026 15:00:00 GMT</D:getlastmodified>
            </D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat>
          </D:response>
          <D:response>
            <D:href>/dav/MicaAgenda/readme.txt</D:href>
            <D:propstat><D:prop><D:getcontentlength>10</D:getcontentlength></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat>
          </D:response>
        </D:multistatus>
        """;

        var entries = WebDavClient.ParsePropfind(xml);

        Assert.Equal(2, entries.Count);
        Assert.Equal("micaagenda-backup-2026-20261224-230000.json", entries[0].Name);
        Assert.Equal(2048, entries[0].Size);
        Assert.NotNull(entries[0].ModifiedAt);
        Assert.Equal("micaagenda-backup-2026-20261220-230000.json", entries[1].Name);
        Assert.Equal(1200, entries[1].Size);
    }

    [Fact]
    public void ParsePropfind_Ignores404PropstatAndGarbage()
    {
        const string xml = """
        <d:multistatus xmlns:d="DAV:">
          <d:response>
            <d:href>/dav/MicaAgenda/micaagenda-backup-2026-20261224-230000.json</d:href>
            <d:propstat><d:prop><d:getcontentlength>999</d:getcontentlength></d:prop><d:status>HTTP/1.1 404 Not Found</d:status></d:propstat>
          </d:response>
        </d:multistatus>
        """;

        var entries = WebDavClient.ParsePropfind(xml);

        var entry = Assert.Single(entries);
        Assert.Equal(0, entry.Size);
        Assert.Empty(WebDavClient.ParsePropfind("not xml"));
    }

    [Fact]
    public void ImportJson_MergesByDefaultAndCanReplaceAll()
    {
        var data = new CalendarData
        {
            Tasks =
            [
                new CalendarTask { Id = Guid.NewGuid(), Date = new DateOnly(2026, 12, 1), Title = "原有任务" }
            ]
        };
        var service = new BackupService(data, new object(), () => new AppConfig());
        try
        {
            var keepId = Guid.NewGuid();
            var json = """
            {"app":"MicaAgenda","version":1,"year":2026,"tasks":[
              {"id":"KEEP-ID","date":"2026-12-02","title":"备份里的任务"},
              {"id":"NEW-ID","date":"2026-12-03","title":"另一条"}
            ]}
            """.Replace("KEEP-ID", keepId.ToString()).Replace("NEW-ID", Guid.NewGuid().ToString());

            var added = service.ImportJson(json);
            Assert.Equal(2, added);
            Assert.Equal(3, data.Tasks.Count);

            // 再次合并：按 Id 去重，不再新增
            Assert.Equal(0, service.ImportJson(json));

            // 覆盖导入：清空现有任务后只保留备份里的两条
            var restored = service.ImportJson(json, replaceExisting: true);
            Assert.Equal(2, restored);
            Assert.Equal(2, data.Tasks.Count);
            Assert.DoesNotContain(data.Tasks, t => t.Title == "原有任务");
        }
        finally
        {
            service.Dispose();
        }
    }

    [Fact]
    public void ImportJson_RejectsUnrecognizedContent()
    {
        var service = new BackupService(new CalendarData(), new object(), () => new AppConfig());
        try
        {
            Assert.Throws<InvalidOperationException>(() => service.ImportJson("{\"foo\":1}"));
        }
        finally
        {
            service.Dispose();
        }
    }
}
