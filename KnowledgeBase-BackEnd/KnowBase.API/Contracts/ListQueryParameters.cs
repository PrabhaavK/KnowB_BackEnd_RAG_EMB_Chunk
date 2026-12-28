using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using KnowledgeBase.Application.Common;
using Microsoft.AspNetCore.Mvc;

namespace KnowBase.API.Contracts;

/// <summary>
/// Standard query string for every list endpoint.
/// <para>Example: <c>?page=2&amp;pageSize=25&amp;sort=-createdUtc,title&amp;search=runbook&amp;filter=status:eq:Ready&amp;filter=byteLength:gt:10000</c></para>
/// </summary>
public sealed class ListQueryParameters
{
    /// <summary>1-based page number.</summary>
    [FromQuery(Name = "page")]
    [Range(1, int.MaxValue)]
    [DefaultValue(1)]
    public int Page { get; set; } = 1;

    /// <summary>Rows per page (1–200).</summary>
    [FromQuery(Name = "pageSize")]
    [Range(1, 200)]
    [DefaultValue(20)]
    public int PageSize { get; set; } = 20;

    /// <summary>Comma-separated column names. Prefix a column with <c>-</c> for descending order, e.g. <c>-createdUtc,title</c>.</summary>
    [FromQuery(Name = "sort")]
    [MaxLength(200)]
    public string? Sort { get; set; }

    /// <summary>Free-text search across the list's searchable columns (case-insensitive).</summary>
    [FromQuery(Name = "search")]
    [MaxLength(200)]
    public string? Search { get; set; }

    /// <summary>
    /// Column filters, repeatable: <c>filter=column:operator:value</c>.
    /// Operators: <c>eq, neq, contains, startswith, gt, gte, lt, lte, in, isnull, notnull</c>.
    /// Use <c>|</c> to separate values for <c>in</c>, e.g. <c>filter=status:in:Ready|Failed</c>.
    /// Dates are ISO-8601 UTC, e.g. <c>filter=createdUtc:gte:2026-01-01</c>.
    /// </summary>
    [FromQuery(Name = "filter")]
    public string[]? Filter { get; set; }

    public ListRequest ToRequest() => new(Page, PageSize, Sort, Search, Filter);
}
