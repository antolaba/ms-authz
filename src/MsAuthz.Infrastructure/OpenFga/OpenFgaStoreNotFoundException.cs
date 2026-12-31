namespace MsAuthz.Infrastructure.OpenFga;

/// <summary>Startup may not create the store and there is none with the configured name.</summary>
public sealed class OpenFgaStoreNotFoundException(string storeName) : Exception(
    $"No OpenFGA store named '{storeName}' exists and OpenFga:CreateStoreIfMissing is off.");
