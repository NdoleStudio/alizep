namespace Api.Http;

public sealed class DependencyUnavailableException(string message) : Exception(message);
