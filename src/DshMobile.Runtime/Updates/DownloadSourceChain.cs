#region

using DshMobile.Core.Network;

#endregion

namespace DshMobile.Runtime.Updates;

/// <summary>
///     Supplies the ordered GitHub source chain for a download (ADR-0040 decision 5). Production: the selection service;
///     tests: a fixed list. A null provider keeps the legacy behaviour (official source only, api.github.com fallback).
/// </summary>
public interface ISourceChainProvider
{
    Task<IReadOnlyList<SourceEndpoint>> GetChainAsync(SourceKind kind, CancellationToken ct);
}

/// <summary>One resolved download attempt: the configured source and the URL its route produces.</summary>
public sealed record DownloadSource(SourceEndpoint Endpoint, Uri Url);

/// <summary>Per-source failure recorded when the chain falls through; carries no URL (a custom prefix may embed a token).</summary>
public sealed record SourceDiagnostic(string SourceId, string Code, string? Message);
