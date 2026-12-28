using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

namespace KnowledgeBase.Application.Common;

/// <summary>
/// Uniform list request used by every list endpoint: paging, multi-column sorting, a global search and
/// per-column filters. Field names are the public (camelCase) column names; only whitelisted fields
/// declared in a <see cref="ListSpec{T}"/> are accepted, so clients can never sort or filter on arbitrary
/// properties.
/// </summary>
/// <param name="Page">1-based page number.</param>
/// <param name="PageSize">Rows per page (clamped to 1–200).</param>
/// <param name="Sort">Comma-separated fields; prefix with '-' for descending, e.g. "-createdUtc,title".</param>
/// <param name="Search">Free text matched against the list's searchable columns.</param>
/// <param name="Filters">Column filters in the form "field:operator:value" (see <see cref="FilterOperators"/>).</param>
public sealed record ListRequest(int Page = 1, int PageSize = 20, string? Sort = null, string? Search = null, IReadOnlyList<string>? Filters = null)
{
    public static ListRequest Default { get; } = new();
}

/// <summary>Supported filter operators.</summary>
public static class FilterOperators
{
    public const string Eq = "eq", Neq = "neq", Contains = "contains", StartsWith = "startswith",
        Gt = "gt", Gte = "gte", Lt = "lt", Lte = "lte", In = "in", IsNull = "isnull", NotNull = "notnull";

    public static readonly IReadOnlyList<string> All = [Eq, Neq, Contains, StartsWith, Gt, Gte, Lt, Lte, In, IsNull, NotNull];
}

/// <summary>Whitelist of sortable / filterable / searchable columns for one list.</summary>
public sealed class ListSpec<T>
{
    private sealed record Field(string Name, LambdaExpression Selector, Type Type, bool Sortable, bool Filterable, LambdaExpression SortSelector, Type SortType);

    private readonly Dictionary<string, Field> _fields = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Expression<Func<T, string?>>> _search = [];
    private string _defaultSort = "";

    public ListSpec<T> Column<TProp>(string name, Expression<Func<T, TProp>> selector, bool sortable = true, bool filterable = true)
    {
        _fields[name] = new Field(name, selector, typeof(TProp), sortable, filterable, selector, typeof(TProp));
        return this;
    }

    /// <summary>Column whose sort order differs from its stored value (e.g. an enum stored as text, sorted by rank).</summary>
    public ListSpec<T> Column<TProp, TSort>(string name, Expression<Func<T, TProp>> selector, Expression<Func<T, TSort>> sortBy, bool filterable = true)
    {
        _fields[name] = new Field(name, selector, typeof(TProp), true, filterable, sortBy, typeof(TSort));
        return this;
    }

    public ListSpec<T> Searchable(params Expression<Func<T, string?>>[] columns)
    {
        _search.AddRange(columns);
        return this;
    }

    public ListSpec<T> DefaultSort(string sort)
    {
        _defaultSort = sort;
        return this;
    }

    public IReadOnlyCollection<string> ColumnNames => _fields.Keys;

    /// <summary>Applies search, filters and sorting (not paging).</summary>
    public IQueryable<T> Apply(IQueryable<T> query, ListRequest request)
    {
        // SQL Server compares case-insensitively; in-memory sources need an explicit comparison.
        var inMemory = query.Provider is not IAsyncQueryProvider;
        query = ApplySearch(query, request.Search, inMemory);
        foreach (var raw in request.Filters ?? [])
            if (!string.IsNullOrWhiteSpace(raw)) query = query.Where(BuildFilter(raw, inMemory));
        return ApplySort(query, string.IsNullOrWhiteSpace(request.Sort) ? _defaultSort : request.Sort!);
    }

    /// <summary>Applies the spec, counts and returns one page. Works for EF Core and in-memory sources.</summary>
    public async Task<PagedResult<T>> ToPageAsync(IQueryable<T> query, ListRequest request, CancellationToken ct)
    {
        var (page, size) = Paging.Normalize(request.Page, request.PageSize, 200);
        var shaped = Apply(query, request);
        if (query.Provider is IAsyncQueryProvider)
        {
            var total = await shaped.CountAsync(ct);
            var items = await shaped.Skip((page - 1) * size).Take(size).ToListAsync(ct);
            return new PagedResult<T>(items, page, size, total);
        }
        var list = shaped.ToList();
        return new PagedResult<T>(list.Skip((page - 1) * size).Take(size).ToList(), page, size, list.Count);
    }

    // ───────────── search ─────────────

    private IQueryable<T> ApplySearch(IQueryable<T> query, string? search, bool inMemory)
    {
        if (string.IsNullOrWhiteSpace(search) || _search.Count == 0) return query;
        var term = search.Trim();
        if (term.Length > 200) term = term[..200];
        var p = Expression.Parameter(typeof(T), "x");
        Expression? body = null;
        foreach (var col in _search)
        {
            var member = Rebind(col, p);
            var notNull = Expression.NotEqual(member, Expression.Constant(null, typeof(string)));
            var contains = TextCall(member, StringContains, StringContainsCi, term, inMemory);
            var clause = Expression.AndAlso(notNull, contains);
            body = body is null ? clause : Expression.OrElse(body, clause);
        }
        return query.Where(Expression.Lambda<Func<T, bool>>(body!, p));
    }

    // ───────────── sort ─────────────

    private IQueryable<T> ApplySort(IQueryable<T> query, string sort)
    {
        var first = true;
        foreach (var token in sort.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var desc = token.StartsWith('-');
            var name = token.TrimStart('-', '+');
            if (!_fields.TryGetValue(name, out var f) || !f.Sortable)
                throw ValidationException.For("sort", $"Cannot sort by '{name}'. Allowed: {string.Join(", ", _fields.Values.Where(x => x.Sortable).Select(x => x.Name))}.");
            var method = (first, desc) switch
            {
                (true, false) => "OrderBy",
                (true, true) => "OrderByDescending",
                (false, false) => "ThenBy",
                _ => "ThenByDescending"
            };
            query = query.Provider.CreateQuery<T>(Expression.Call(typeof(Queryable), method, [typeof(T), f.SortType],
                query.Expression, Expression.Quote(f.SortSelector)));
            first = false;
        }
        return query;
    }

    // ───────────── filters ─────────────

    private Expression<Func<T, bool>> BuildFilter(string raw, bool inMemory)
    {
        var parts = raw.Split(':', 3);
        if (parts.Length < 2)
            throw ValidationException.For("filter", $"Invalid filter '{raw}'. Use field:operator:value.");
        var (name, op, value) = (parts[0].Trim(), parts[1].Trim().ToLowerInvariant(), parts.Length == 3 ? parts[2] : "");
        if (!_fields.TryGetValue(name, out var f) || !f.Filterable)
            throw ValidationException.For("filter", $"Cannot filter by '{name}'. Allowed: {string.Join(", ", _fields.Values.Where(x => x.Filterable).Select(x => x.Name))}.");
        if (!FilterOperators.All.Contains(op))
            throw ValidationException.For("filter", $"Unknown operator '{op}'. Allowed: {string.Join(", ", FilterOperators.All)}.");

        var p = Expression.Parameter(typeof(T), "x");
        var member = Rebind(f.Selector, p);
        var type = f.Type;
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        var nullable = !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;

        Expression body;
        switch (op)
        {
            case FilterOperators.IsNull or FilterOperators.NotNull:
                if (!nullable) throw ValidationException.For("filter", $"'{name}' cannot be null.");
                var nul = Expression.Constant(null, type);
                body = op == FilterOperators.IsNull ? Expression.Equal(member, nul) : Expression.NotEqual(member, nul);
                break;

            case FilterOperators.Contains or FilterOperators.StartsWith:
                if (underlying != typeof(string))
                    throw ValidationException.For("filter", $"'{op}' is only valid for text columns ('{name}' is not text).");
                var call = op == FilterOperators.Contains
                    ? TextCall(member, StringContains, StringContainsCi, value, inMemory)
                    : TextCall(member, StringStartsWith, StringStartsWithCi, value, inMemory);
                body = Expression.AndAlso(Expression.NotEqual(member, Expression.Constant(null, typeof(string))), call);
                break;

            case FilterOperators.In:
                var values = value.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(v => Expression.Constant(Convert(v, underlying, name), type)).ToList();
                if (values.Count == 0) throw ValidationException.For("filter", $"'in' needs values separated by '|', e.g. {name}:in:a|b.");
                body = values.Select(v => (Expression)Expression.Equal(member, v)).Aggregate(Expression.OrElse);
                break;

            default:
                if (op is FilterOperators.Gt or FilterOperators.Gte or FilterOperators.Lt or FilterOperators.Lte
                    && (underlying == typeof(string) || underlying == typeof(bool) || underlying.IsEnum))
                    throw ValidationException.For("filter", $"'{op}' is not valid for '{name}'.");
                var constant = Expression.Constant(string.IsNullOrEmpty(value) && nullable ? null : Convert(value, underlying, name), type);
                body = op switch
                {
                    FilterOperators.Eq => Expression.Equal(member, constant),
                    FilterOperators.Neq => Expression.NotEqual(member, constant),
                    FilterOperators.Gt => Expression.GreaterThan(member, constant),
                    FilterOperators.Gte => Expression.GreaterThanOrEqual(member, constant),
                    FilterOperators.Lt => Expression.LessThan(member, constant),
                    _ => Expression.LessThanOrEqual(member, constant)
                };
                break;
        }
        return Expression.Lambda<Func<T, bool>>(body, p);
    }

    private static object Convert(string value, Type type, string field)
    {
        try
        {
            if (type == typeof(string)) return value;
            if (type.IsEnum) return Enum.Parse(type, value, ignoreCase: true);
            if (type == typeof(bool)) return bool.Parse(value);
            if (type == typeof(Guid)) return Guid.Parse(value);
            if (type == typeof(DateTime))
                return DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
            if (type == typeof(DateOnly)) return DateOnly.Parse(value, CultureInfo.InvariantCulture);
            return System.Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidCastException or OverflowException)
        {
            var hint = type.IsEnum ? $" Allowed: {string.Join(", ", Enum.GetNames(type))}." : "";
            throw ValidationException.For("filter", $"'{value}' is not a valid value for '{field}'.{hint}");
        }
    }

    private static Expression Rebind(LambdaExpression selector, ParameterExpression p) =>
        new ParameterRebinder(selector.Parameters[0], p).Visit(selector.Body);

    private sealed class ParameterRebinder(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }

    private static Expression TextCall(Expression member, System.Reflection.MethodInfo sql, System.Reflection.MethodInfo ci, string value, bool inMemory) =>
        inMemory
            ? Expression.Call(member, ci, Expression.Constant(value), Expression.Constant(StringComparison.OrdinalIgnoreCase))
            : Expression.Call(member, sql, Expression.Constant(value));

    private static readonly System.Reflection.MethodInfo StringContainsCi = typeof(string).GetMethod(nameof(string.Contains), [typeof(string), typeof(StringComparison)])!;
    private static readonly System.Reflection.MethodInfo StringStartsWithCi = typeof(string).GetMethod(nameof(string.StartsWith), [typeof(string), typeof(StringComparison)])!;
    private static readonly System.Reflection.MethodInfo StringContains = typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;
    private static readonly System.Reflection.MethodInfo StringStartsWith = typeof(string).GetMethod(nameof(string.StartsWith), [typeof(string)])!;
}

public static class PagedResultExtensions
{
    /// <summary>Projects the items of a page while keeping the paging metadata.</summary>
    public static PagedResult<TOut> Map<TIn, TOut>(this PagedResult<TIn> page, Func<TIn, TOut> map) =>
        new(page.Items.Select(map).ToList(), page.Page, page.PageSize, page.Total);
}
