namespace Narratum.Llm.LmStudio;

/// <summary>
/// Encodes an LM Studio model as <c>lmstudio:{key}</c> so it travels through <c>llm.model</c>
/// like any other id — exactly as <c>azure:</c> does — and the router can send it to the right
/// server.
/// </summary>
public static class LmStudioModelRef
{
    /// <summary>Prefix marking a model served by LM Studio.</summary>
    public const string Prefix = "lmstudio:";

    /// <summary>True when the id designates an LM Studio model.</summary>
    public static bool IsLmStudioModel(string? model)
        => model is not null && model.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Builds the routed id of an LM Studio model key.</summary>
    public static string Compose(string modelKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelKey);
        return Prefix + modelKey;
    }

    /// <summary>The bare model key LM Studio expects in the request.</summary>
    public static string Parse(string model)
    {
        if (!IsLmStudioModel(model))
            throw new InvalidOperationException($"Not an LM Studio model id: '{model}'");

        var key = model[Prefix.Length..];
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException($"Malformed LM Studio model id: '{model}'");

        return key;
    }
}
