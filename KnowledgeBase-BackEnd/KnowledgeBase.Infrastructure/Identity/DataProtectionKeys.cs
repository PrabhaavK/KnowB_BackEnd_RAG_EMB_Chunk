using System.Xml.Linq;
using Dapper;
using KnowledgeBase.Persistence.Jobs;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.Logging;

namespace KnowledgeBase.Infrastructure.Identity;

/// <summary>
/// Stores the ASP.NET Core Data Protection key ring in SQL Server (ops.DataProtectionKeys) so that email
/// confirmation / password reset tokens and any protected payloads stay valid across restarts and across
/// multiple API instances behind a load balancer. Keys are encrypted at rest by SQL Server permissions only;
/// protect the database accordingly (or add ProtectKeysWith* when a certificate is available).
/// </summary>
public sealed class SqlDataProtectionKeyRepository(SqlConnectionFactory connections, ILogger<SqlDataProtectionKeyRepository> logger) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var connection = connections.Open();
        var rows = connection.Query<string>("SELECT Xml FROM ops.DataProtectionKeys ORDER BY Id");
        var elements = new List<XElement>();
        foreach (var xml in rows)
        {
            try { elements.Add(XElement.Parse(xml)); }
            catch (Exception ex) { logger.LogWarning(ex, "Skipping unreadable data protection key"); }
        }
        return elements;
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        using var connection = connections.Open();
        connection.Execute("""
            IF NOT EXISTS (SELECT 1 FROM ops.DataProtectionKeys WHERE FriendlyName = @friendlyName)
                INSERT INTO ops.DataProtectionKeys (FriendlyName, Xml) VALUES (@friendlyName, @xml);
            """, new { friendlyName, xml = element.ToString(SaveOptions.DisableFormatting) });
        logger.LogInformation("Stored data protection key {FriendlyName}", friendlyName);
    }
}
