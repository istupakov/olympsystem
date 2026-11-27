using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Olymp.Domain;
using Olymp.WebApp.Services.Contests;

using Xunit;

namespace Olymp.IntegrationTests.Services.Contests;

public partial class ContestImportTests
{
    [Fact]
    public async Task JsonNormalizationOverridesGlobalEndingsAndOnlyAffectsSuppliedTests()
    {
        var setup = await SetupAsync();
        await using var scope = site.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ContestImportService>();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        var zip = Package(new { number = 1, name = "Normalize", testNormalization = new { lineEndings = "lf", finalNewline = true } });
        var preview = await PrepareAsync(service, setup.Actor, setup.Contest.Id, zip);
        var row = Assert.Single(preview.Rows);
        Assert.Equal(new byte[] { 0, 255, 10 }, row.Tests[0].Input);
        Assert.Equal(new byte[] { 2, 10 }, row.Tests[0].Output);
        preview.LineEndings = ImportLineEndings.Lf;
        preview.LineEndings = ImportLineEndings.Crlf;
        Assert.Equal(new byte[] { 0, 255, 10 }, row.Tests[0].Input);
        await service.EnsureValidatorAsync(setup.Actor, preview, row, Token);
        int id = await service.SaveAsync(setup.Actor, preview, row, Token);
        var saved = await db.Tests.AsNoTracking().Where(t => t.ProblemId == id).OrderBy(t => t.Number).ToArrayAsync(Token);
        var retained = await PrepareAsync(service, setup.Actor, setup.Contest.Id,
            Package(new { id, testNormalization = new { lineEndings = "crlf", removeTabs = true } }, tests: false));
        Assert.Equal(saved.Select(t => t.Input), retained.Rows[0].Tests.Select(t => t.Input));
        Assert.Equal(saved.Select(t => t.Output), retained.Rows[0].Tests.Select(t => t.Output));
    }
}
