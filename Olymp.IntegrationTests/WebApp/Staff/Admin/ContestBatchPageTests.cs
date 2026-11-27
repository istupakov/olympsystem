using AngleSharp.Html.Parser;

using Microsoft.Extensions.DependencyInjection;

using Olymp.Domain;
using Olymp.IntegrationTests.WebApp.Shared;
using Olymp.Tests.Shared;
using Olymp.WebApp;
using Olymp.WebApp.Components.Pages.Staff.Jury;
using Olymp.WebApp.Components.Staff;
using Olymp.WebApp.Resources;

using Xunit;

namespace Olymp.IntegrationTests.WebApp.Staff.Admin;

public class ContestBatchPageTests(WebAppFactory factory) : StaffComponentTests(factory)
{
    [Theory]
    [InlineData(RoleNames.Jury, false)]
    [InlineData(RoleNames.Jury, true)]
    [InlineData(RoleNames.Admin, false)]
    [InlineData(RoleNames.Admin, true)]
    public async Task ContestListsDoNotContainBatchActions(string role, bool archive)
    {
        var user = await _factory.AddUserAsync();
        await GrantRoleAsync(user.Id, role);
        var markup = await RenderAsync<ContestList>(archive ? "/jury/contests/archive" : "/jury/contests",
            new() { [nameof(ContestList.View)] = archive ? "archive" : null }, Staff(user.Id, role));
        using var html = await new HtmlParser().ParseDocumentAsync(markup);
        Assert.DoesNotContain(html.QuerySelectorAll("th"), cell => cell.TextContent.Contains(SiteResources.StaffActions, StringComparison.Ordinal));
        Assert.DoesNotContain(html.QuerySelectorAll("button"), b => b.TextContent == SiteResources.ContestBatchPdf || b.TextContent == SiteResources.ContestBatchDelete);
    }

    [Fact]
    public async Task BatchPreviewRequiresConfirmationAndDoesNotRunTheOperation()
    {
        var user = await _factory.AddUserAsync();
        await GrantRoleAsync(user.Id, RoleNames.Admin);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        var contest = TestEntities.CreateContest("Batch preview", DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(-1));
        var problem = TestEntities.CreateProblem(contest);
        problem.Text = "Statement";
        db.Problems.Add(problem);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var markup = await RenderAsync<ContestBatchActions>("/admin/contests/maintenance/pdf", [], Staff(user.Id), async component =>
        {
            await ActAsync(component, "RunAsync");
            await ActAsync(component, "PreviewAsync");
        });
        using var html = await new HtmlParser().ParseDocumentAsync(markup);
        Assert.NotNull(html.QuerySelector(".alert-warning"));
        Assert.Contains(SiteResources.StaffConfirm, html.Body!.TextContent);
        Assert.Null(html.QuerySelector("tbody"));
    }
}
