using System.Security.Claims;
using System.Text;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Olymp.Domain;
using Olymp.Tests.Shared;
using Olymp.WebApp;
using Olymp.WebApp.Services;
using Olymp.WebApp.Services.Contests;

using Xunit;

namespace Olymp.IntegrationTests.Services.Contests;

[Collection("Contest management")]
public class MaterialRosterTests(ContestServiceFixture site) : IClassFixture<ContestServiceFixture>
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task UnchangedRosterPreservesProfileNamesWhenDescriptionChanges(string? memberInfos)
    {
        var token = TestContext.Current.CancellationToken;
        var admin = await site.AddUserAsync(RoleNames.Admin);
        var actor = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, admin.Id.ToString()), new(ClaimTypes.Role, RoleNames.Admin)], "Test"));
        var member = await site.AddUserAsync();
        var contest = await site.AddContestAsync();
        await using var scope = site.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(contest);
        db.Attach(member);
        var team = TestEntities.CreateCompetitor(contest, "Roster team");
        team.MemberInfos = memberInfos;
        team.Members.Add(member);
        db.Competitors.Add(team);
        await db.SaveChangesAsync(token);

        byte[] archive = ProblemArchives.Zip(
            (contest.Abbr + "/contest.json", JsonSerializer.SerializeToUtf8Bytes(new { id = contest.Id })),
            (contest.Abbr + "/description.html", Encoding.UTF8.GetBytes("Updated description")),
            (contest.Abbr + "/participants.jsonl", JsonSerializer.SerializeToUtf8Bytes(new { id = team.Id, members = new[] { new { name = member.Name, userId = member.Id } } })));
        var service = scope.ServiceProvider.GetRequiredService<MaterialImportService>();
        using var input = new MemoryStream(archive);
        var preview = Assert.Single(await service.PreviewAsync(actor, input, token));
        Assert.Null(preview.Error);
        Assert.Single(preview.Changes);
        await service.SaveAsync(actor, preview, token);
        db.ChangeTracker.Clear();

        var saved = await db.Competitors.Include(t => t.Members).SingleAsync(t => t.Id == team.Id, token);
        Assert.Equal(memberInfos, saved.MemberInfos);
        Assert.Equal(member.Id, Assert.Single(saved.Members).Id);
        Assert.Equal("Updated description", await db.Contests.Where(c => c.Id == contest.Id).Select(c => c.Description).SingleAsync(token));
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("omitted")]
    [InlineData("wrong-id")]
    [InlineData("wrong-null")]
    [InlineData("count")]
    [InlineData("empty-name")]
    public async Task RosterRoundTripUpdatesOnlyNamesAndRejectsChangedBindings(string mode)
    {
        var token = TestContext.Current.CancellationToken;
        var admin = await site.AddUserAsync(RoleNames.Admin);
        var actor = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, admin.Id.ToString()), new(ClaimTypes.Role, RoleNames.Admin)], "Test"));
        var member = await site.AddUserAsync();
        var contest = await site.AddContestAsync();
        await using var scope = site.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        db.Attach(contest);
        db.Attach(member);
        var team = TestEntities.CreateCompetitor(contest, "Roster team");
        team.MemberInfos = $"Old name;{member.Id};Guest;";
        team.Members.Add(member);
        db.Competitors.Add(team);
        await db.SaveChangesAsync(token);
        string originalProfile = member.Name;
        var export = await scope.ServiceProvider.GetRequiredService<ContestExportService>().ExportAsync(contest.Id, new(Participants: true), token);
        await using (export.Stream)
        using (var zip = new System.IO.Compression.ZipArchive(export.Stream))
        using (var reader = new StreamReader(zip.GetEntry(contest.Abbr + "/participants.jsonl")!.Open()))
        {
            using var json = JsonDocument.Parse((await reader.ReadLineAsync(token))!);
            var members = json.RootElement.GetProperty("members");
            Assert.Equal("Old name", members[0].GetProperty("name").GetString());
            Assert.Equal(member.Id, members[0].GetProperty("userId").GetInt32());
            Assert.Equal(JsonValueKind.Null, members[1].GetProperty("userId").ValueKind);
        }
        object[] roster = mode switch
        {
            "omitted" => [new { name = "New name" }, new { name = "New guest" }],
            "wrong-id" => [new { name = "New name", userId = member.Id + 1000 }, new { name = "New guest", userId = (int?)null }],
            "wrong-null" => [new { name = "New name", userId = (int?)null }, new { name = "New guest", userId = (int?)null }],
            "count" => [],
            "empty-name" => [new { name = " ", userId = member.Id }, new { name = "New guest", userId = (int?)null }],
            _ => [new { name = "New name", userId = member.Id }, new { name = "New guest", userId = (int?)null }]
        };
        byte[] archive = ProblemArchives.Zip(
            (contest.Abbr + "/contest.json", JsonSerializer.SerializeToUtf8Bytes(new { id = contest.Id })),
            (contest.Abbr + "/participants.jsonl", JsonSerializer.SerializeToUtf8Bytes(new { id = team.Id, members = roster })));
        var service = scope.ServiceProvider.GetRequiredService<MaterialImportService>();
        using var input = new MemoryStream(archive);
        var preview = Assert.Single(await service.PreviewAsync(actor, input, token));
        if (mode is not ("valid" or "omitted"))
        {
            Assert.NotNull(preview.Error);
            Assert.Equal($"Old name;{member.Id};Guest;", await db.Competitors.Where(t => t.Id == team.Id).Select(t => t.MemberInfos).SingleAsync(token));
            return;
        }
        Assert.Null(preview.Error);
        Assert.Equal(2, preview.Changes.Count);
        await service.SaveAsync(actor, preview, token);
        db.ChangeTracker.Clear();
        var saved = await db.Competitors.Include(t => t.Members).SingleAsync(t => t.Id == team.Id, token);
        Assert.Equal($"New name;{member.Id};New guest;", saved.MemberInfos);
        Assert.Equal(member.Id, Assert.Single(saved.Members).Id);
        Assert.Equal(originalProfile, Assert.Single(saved.Members).Name);
        using var repeated = new MemoryStream(archive);
        Assert.Empty(Assert.Single(await service.PreviewAsync(actor, repeated, token)).Changes);
    }
}
