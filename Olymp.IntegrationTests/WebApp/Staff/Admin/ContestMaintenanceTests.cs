using System.Net;

using AngleSharp.Html.Parser;

using Olymp.IntegrationTests.WebApp.Shared;
using Olymp.WebApp;
using Olymp.WebApp.Components.Pages.Staff.Admin;
using Olymp.WebApp.Resources;

using Xunit;

namespace Olymp.IntegrationTests.WebApp.Staff.Admin;

public class ContestMaintenanceTests(WebAppFactory factory) : StaffComponentTests(factory)
{
    [Theory]
    [InlineData(RoleNames.Jury)]
    [InlineData(RoleNames.Admin)]
    public async Task MaintenanceRoutesRequireAdministrator(string role)
    {
        var user = await _factory.AddUserAsync();
        await GrantRoleAsync(user.Id, role);
        using var client = await _factory.LoginAsync(user.UserName!);
        foreach (string view in new[] { "", "pdf", "zip", "tests", "import" })
        {
            using var response = await client.GetAsync("/admin/contests/maintenance/" + view, TestContext.Current.CancellationToken);
            Assert.Equal(role == RoleNames.Admin ? HttpStatusCode.OK : HttpStatusCode.Redirect, response.StatusCode);
            if (role == RoleNames.Jury) Assert.Contains("AccessDenied", response.Headers.Location!.ToString());
        }
    }

    [Theory]
    [InlineData("pdf")]
    [InlineData("zip")]
    [InlineData("tests")]
    public async Task EachTabOnlyContainsItsOperation(string view)
    {
        var user = await _factory.AddUserAsync();
        await GrantRoleAsync(user.Id, RoleNames.Admin);
        var markup = await RenderAsync<ContestMaintenance>("/admin/contests/maintenance/" + view,
            new() { [nameof(ContestMaintenance.View)] = view }, Staff(user.Id));
        using var html = await new HtmlParser().ParseDocumentAsync(markup);
        Assert.Equal(4, html.QuerySelectorAll("nav[aria-label] a").Length);
        Assert.Single(html.QuerySelectorAll("nav[aria-label] a.active"));
        Assert.Equal(view == "tests" ? SiteResources.TestFormatTitle : SiteResources.MaterialPreview,
            Assert.Single(html.QuerySelectorAll("button")).TextContent);
    }
}
