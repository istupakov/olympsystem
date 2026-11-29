using System.Text;

using Markdig.Extensions.Tables;
using Markdig.Syntax;

namespace Olymp.Statements;

public sealed partial class StatementDocument
{
    private void ValidateTable(Table table)
    {
        if (table.ColumnDefinitions.Count == 0 || table.FirstOrDefault() is not TableRow { IsHeader: true })
            Error(table, "Construct");
        foreach (var block in table)
        {
            if (block is not TableRow row || row.Count != table.ColumnDefinitions.Count)
            {
                Error(block, "Construct");
                continue;
            }
            foreach (var child in row)
            {
                if (child is not TableCell { ColumnSpan: 1, RowSpan: 1 } cell)
                {
                    Error(child, "Construct");
                    continue;
                }
                if (cell.Count > 1) Error(cell, "Construct");
                foreach (var content in cell)
                    if (content is ParagraphBlock { Inline: { } inline }) ValidateInline(inline, inTable: true);
                    else Error(content, "Construct");
            }
        }
    }

    private void RenderTable(StringBuilder result, Table table, bool latex)
    {
        if (latex)
        {
            result.Append("\\noindent\\begin{tabular}{|");
            foreach (var column in table.ColumnDefinitions)
                result.Append(column.Alignment switch { TableColumnAlign.Center => 'c', TableColumnAlign.Right => 'r', _ => 'l' }).Append('|');
            result.Append("}\n\\hline\n");
            foreach (var row in table.Cast<TableRow>())
            {
                for (int index = 0; index < row.Count; index++)
                {
                    if (index != 0) result.Append(" & ");
                    RenderTableCell(result, (TableCell)row[index], true);
                }
                result.Append(" \\\\ \\hline\n");
            }
            result.Append("\\end{tabular}\n\n");
        }
        else
        {
            result.Append("<div class=\"table-responsive\"><table class=\"table table-sm table-bordered border-dark-subtle w-auto\">");
            foreach (bool header in new[] { true, false })
            {
                result.Append(header ? "<thead>" : "<tbody>");
                foreach (var row in table.Cast<TableRow>())
                {
                    if (row.IsHeader != header) continue;
                    result.Append("<tr>");
                    for (int index = 0; index < row.Count; index++)
                    {
                        string alignment = table.ColumnDefinitions[index].Alignment switch
                        {
                            TableColumnAlign.Center => "text-center",
                            TableColumnAlign.Right => "text-end",
                            _ => "text-start"
                        };
                        result.Append(header ? "<th scope=\"col\" class=\"fw-normal " : "<td class=\"").Append(alignment).Append("\">");
                        RenderTableCell(result, (TableCell)row[index], false);
                        result.Append(header ? "</th>" : "</td>");
                    }
                    result.Append("</tr>");
                }
                result.Append(header ? "</thead>" : "</tbody>");
            }
            result.Append("</table></div>");
        }
    }

    private void RenderTableCell(StringBuilder result, TableCell cell, bool latex)
    {
        foreach (var paragraph in cell.Cast<ParagraphBlock>())
            RenderInline(result, paragraph.Inline!, latex, "");
    }
}
