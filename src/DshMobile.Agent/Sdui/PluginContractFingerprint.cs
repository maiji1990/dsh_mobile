#region

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

#endregion

namespace DshMobile.Agent.Sdui;

/// <summary>
///     契约指纹（ADR-0038 决策 5）：只对派生器实际消费的中间契约做确定性序列化后取 SHA-256，
///     用于版本化缓存的失效判断。不持久化契约原文，也不包含路径、凭据或包内容。
/// </summary>
public static class PluginContractFingerprint
{
    /// <summary>计算契约的稳定 SHA-256；同一 <see cref="PluginContract" /> 输入总是得到同一结果。</summary>
    public static string Compute(PluginContract contract)
    {
        ArgumentNullException.ThrowIfNull(contract);
        var json = JsonSerializer.Serialize(contract, PluginSduiJsonContext.Default.PluginContract);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>判断缓存中的哈希是否仍是当前指纹；空值一律视为不可比较（legacy），不用于失效。</summary>
    public static bool IsCurrent(string? cachedHash, string? currentHash)
    {
        return !string.IsNullOrWhiteSpace(cachedHash) &&
               !string.IsNullOrWhiteSpace(currentHash) &&
               string.Equals(cachedHash.Trim(), currentHash.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
