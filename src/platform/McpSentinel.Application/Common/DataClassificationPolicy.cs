using McpSentinel.Domain.Common;
using McpSentinel.Domain.Models;

namespace McpSentinel.Application.Common;

/// <summary>
/// SECURITY §7: data sent to a model is classified at the maximum of the project and the server environment, and a
/// provider may receive it only up to its <see cref="ModelProvider.MaxDataClassification"/>. Checked when a model
/// configuration is written (against the project) and again when an execution is created (against the effective level).
/// </summary>
public static class DataClassificationPolicy
{
    public static DataClassification Effective(DataClassification project, DataClassification? serverEnvironment) =>
        serverEnvironment is { } s && s > project ? s : project;

    public static void RequireProviderMayReceive(ModelProvider provider, DataClassification classification)
    {
        if (!provider.Enabled)
            throw new RequestValidationException("provider-disabled", $"Provider '{provider.Key}' is disabled.");
        if (!provider.MayReceive(classification))
            throw new RequestValidationException("classification-not-permitted",
                $"Provider '{provider.Key}' ({ApiEnum.Format(provider.NetworkLocation)}) may receive data up to '{ApiEnum.Format(provider.MaxDataClassification)}', " +
                $"but this data is '{ApiEnum.Format(classification)}'.");
    }
}
