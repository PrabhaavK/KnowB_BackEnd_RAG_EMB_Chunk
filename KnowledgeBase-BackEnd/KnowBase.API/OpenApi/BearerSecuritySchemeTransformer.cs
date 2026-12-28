using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace KnowBase.API.OpenApi;

/// <summary>
/// Document-level OpenAPI metadata: title/description per API version and two security schemes —
/// <c>oauth2</c> (password flow → Swagger "Authorize" asks for email + password) and <c>Bearer</c> (paste a JWT).
/// </summary>
public sealed class BearerSecuritySchemeTransformer : IOpenApiDocumentTransformer
{
    public const string OAuthScheme = "oauth2";
    public const string BearerScheme = "Bearer";

    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        var version = context.DocumentName; // "v1", "v2", ...
        document.Info.Title = "KnowledgeHub AI API";
        document.Info.Version = version;
        document.Info.Description = """
            AI-powered knowledge transfer: projects, documents, grounded chat, KT sessions, onboarding, assessments and knowledge gaps.

            **Sign in:** click **Authorize** → *oauth2 (password)* → enter your email and password → **Authorize**.
            Alternatively call `POST /auth/login` and paste the `accessToken` under *Bearer*.

            **Lists:** every list endpoint accepts `page`, `pageSize` (≤ 200), `sort` (e.g. `-createdUtc,title`), `search`
            and repeatable `filter=column:operator:value` (operators `eq, neq, contains, startswith, gt, gte, lt, lte, in, isnull, notnull`).
            Responses contain `items`, `page`, `pageSize`, `total` and `totalPages`.

            **Errors:** RFC 7807 `application/problem+json` with a stable `code`, `correlationId` and, for validation errors, `errors`.
            """;

        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes[OAuthScheme] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.OAuth2,
            Description = "Email and password sign-in (OAuth 2.0 password grant).",
            Flows = new OpenApiOAuthFlows
            {
                Password = new OpenApiOAuthFlow
                {
                    TokenUrl = new Uri($"/api/{version}/auth/token", UriKind.Relative),
                    Scopes = new Dictionary<string, string>()
                }
            }
        };
        document.Components.SecuritySchemes[BearerScheme] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            In = ParameterLocation.Header,
            Description = "Paste the accessToken only (without the word Bearer)."
        };
        return Task.CompletedTask;
    }
}

/// <summary>Marks protected operations with the security requirement (either scheme) and leaves anonymous ones open.</summary>
public sealed class AuthorizeOperationTransformer : IOpenApiOperationTransformer
{
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<IAllowAnonymous>().Any() || !metadata.OfType<IAuthorizeData>().Any()) return Task.CompletedTask;

        var document = context.Document;
        operation.Security ??= [];
        operation.Security.Add(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(BearerSecuritySchemeTransformer.OAuthScheme, document)] = [] });
        operation.Security.Add(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(BearerSecuritySchemeTransformer.BearerScheme, document)] = [] });
        return Task.CompletedTask;
    }
}
