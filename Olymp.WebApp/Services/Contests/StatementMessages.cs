using Olymp.Statements;
using Olymp.WebApp.Resources;

namespace Olymp.WebApp.Services.Contests;

public static class StatementMessages
{
    public static string Diagnostic(StatementDiagnostic diagnostic)
    {
        string message = diagnostic.Code switch
        {
            "Title" => SiteResources.StatementTitleError,
            "Section" => SiteResources.StatementSectionError,
            "Sections" => SiteResources.StatementSectionsError,
            "Math" => SiteResources.StatementMathError,
            "Quote" => diagnostic.QuotedText is null ? SiteResources.StatementUnpairedQuoteError : SiteResources.StatementQuoteError,
            "Image" => SiteResources.StatementImageError,
            "Size" => SiteResources.StatementSizeError,
            _ => SiteResources.StatementConstructError
        };
        if (diagnostic.QuotedText is { } quotedText)
            message = string.Format(SiteResources.StatementDiagnosticQuotedText, message, quotedText);
        return diagnostic.Column is { } column
            ? string.Format(SiteResources.StatementDiagnosticAtColumn, diagnostic.Line, column, message)
            : string.Format(SiteResources.StatementDiagnostic, diagnostic.Line, message);
    }
}
