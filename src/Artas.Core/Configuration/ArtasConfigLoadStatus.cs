namespace Artas.Core.Configuration;

public enum ArtasConfigLoadStatus
{
    Valid,
    MissingUsingDefaults,
    Migrated,
    CorruptUsingFailClosedDefaults,
}
