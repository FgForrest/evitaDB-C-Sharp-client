namespace EvitaDB.Client.Exceptions;

/// <summary>
/// Thrown when a partially loaded entity is enriched (see <see cref="EvitaClientSession.EnrichEntity"/>) but it no
/// longer exists on the server. Mirrors Java's <c>io.evitadb.api.exception.EntityAlreadyRemovedException</c>.
/// </summary>
public class EntityAlreadyRemovedException : EvitaInvalidUsageException
{
    public string EntityType { get; }
    public int EntityPrimaryKey { get; }

    public EntityAlreadyRemovedException(string entityType, int entityPrimaryKey)
        : base($"Entity `{entityType}` with primary key `{entityPrimaryKey}` cannot be enriched because it has been already removed.")
    {
        EntityType = entityType;
        EntityPrimaryKey = entityPrimaryKey;
    }
}
