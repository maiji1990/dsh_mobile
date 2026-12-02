namespace DshMobile.Agent.Tests.Sdui;

/// <summary>
///     <c>dsh-opencode-go@0.5.2</c> 公开 <c>lib/types/contracts.d.ts</c> 的结构等价声明（去注释、非逐字复制）。
///     用于锁定 .d.ts 受限子集解析：模块增强里的 TypertRemoteNamespaceMap、方法签名、参数、
///     interface/type 别名、extends、readonly 数组、字符串字面量联合与可选属性。
///     真实包 tarball SHA-256：d8e1a29bcd60e40b08ae3fd6971164cda5671dcb05a0778d1296490b37a45cff。
/// </summary>
internal static class SduiDtsFixtures
{
    public const string OpenCodeGo052Contracts = """
                                                 declare module '@deepseek-ai/dsh-typert-protocol' {
                                                   interface RemoteErrorDetailsMap {
                                                     'opencode-go/usage-unavailable': {
                                                       readonly retryable: boolean;
                                                       readonly retainPrevious: boolean;
                                                     };
                                                   }

                                                   interface TypertRemoteNamespaceMap {
                                                     opencodeGoModels: {
                                                       read(): Promise<RemoteResult<GoModelCatalog>>;
                                                       probe(input: ConnectionProbeInput): Promise<RemoteResult<ConnectionProbeResult>>;
                                                     };
                                                   }
                                                 }

                                                 declare module '@deepseek-ai/dsh-typert-protocol' {
                                                   interface TypertRemoteNamespaceMap {
                                                     opencodeGoUsage: {
                                                       read(): Promise<RemoteResult<GoUsage>>;
                                                       readAccount(ref: string): Promise<RemoteResult<GoUsage>>;
                                                     };
                                                   }
                                                 }

                                                 declare module '@deepseek-ai/dsh-typert-protocol' {
                                                   interface TypertRemoteNamespaceMap {
                                                     opencodeGoAccounts: {
                                                       execute(command: AccountCommand): Promise<RemoteResult<SettingsWriteResult>>;
                                                     };
                                                   }
                                                 }

                                                 declare module '@deepseek-ai/dsh-typert-protocol' {
                                                   interface TypertRemoteNamespaceMap {
                                                     opencodeGoAnalytics: {
                                                       read(query: AnalyticsQuery, signal?: AbortSignal): Promise<RemoteResult<AnalyticsReport>>;
                                                       exportCsv(query: AnalyticsQuery, signal?: AbortSignal): Promise<RemoteResult<AnalyticsExport>>;
                                                     };
                                                   }
                                                 }

                                                 export type ModelSource = 'go' | 'free';

                                                 export interface GoModel {
                                                   id: string;
                                                   source?: ModelSource;
                                                   name?: string;
                                                   contextWindow?: number;
                                                   maxTokens?: number;
                                                   deprecated?: boolean;
                                                   releaseDate?: string;
                                                 }

                                                 export interface GoCatalogSourceStatus {
                                                   readonly updatedAt?: number;
                                                   readonly error?: string;
                                                   readonly warning?: string;
                                                 }

                                                 export interface GoModelCatalog {
                                                   readonly models: readonly GoModel[];
                                                   readonly stale: boolean;
                                                   readonly error?: string;
                                                   readonly sources?: {
                                                     readonly go: GoCatalogSourceStatus;
                                                     readonly free: GoCatalogSourceStatus;
                                                   };
                                                 }

                                                 export interface ConnectionProbeInput {
                                                   baseURL?: string;
                                                   freeBaseURL?: string;
                                                   proxyURL?: string;
                                                   includeFree?: boolean;
                                                 }

                                                 export interface ProbeEndpointResult {
                                                   readonly ok: boolean;
                                                   readonly url?: string;
                                                   readonly status?: number;
                                                   readonly latencyMs: number;
                                                   readonly modelCount?: number;
                                                   readonly error?: string;
                                                 }

                                                 export interface ConnectionProbeResult {
                                                   readonly go: ProbeEndpointResult;
                                                   readonly free?: ProbeEndpointResult;
                                                 }

                                                 export interface UsageWindow {
                                                   status: 'ok' | 'rate-limited';
                                                   percent: number;
                                                   resetsAt: string;
                                                 }

                                                 export interface GoUsage {
                                                   source?: string;
                                                   rolling: UsageWindow;
                                                   weekly: UsageWindow;
                                                   monthly: UsageWindow;
                                                 }

                                                 export type AccountCommand =
                                                   | { kind: 'add'; id: string; name: string; key: string; }
                                                   | { kind: 'remove'; ref: string; }
                                                   | { kind: 'auto-switch'; value: boolean; };

                                                 export type SettingsWriteResult = 'applied' | 'rejected' | 'unknown';

                                                 export type AnalyticsRange = 'today' | '7d' | '30d' | '90d';

                                                 export interface AnalyticsQuery {
                                                   accountRef: string;
                                                   range: AnalyticsRange;
                                                   refresh?: boolean;
                                                 }

                                                 export interface AnalyticsTotals {
                                                   requests: string;
                                                   inputTokens: string;
                                                   outputTokens: string;
                                                   tokens: string;
                                                   costMicroCents: string;
                                                 }

                                                 export interface AnalyticsModelRow extends AnalyticsTotals {
                                                   provider: string;
                                                   model: string;
                                                 }

                                                 export interface AnalyticsDayRow extends AnalyticsTotals {
                                                   day: string;
                                                 }

                                                 export interface AnalyticsReport {
                                                   accountRef: string;
                                                   source: string;
                                                   generatedAt: number;
                                                   period: AnalyticsRange;
                                                   range: {
                                                     from: number;
                                                     to: number;
                                                   };
                                                   timeZone: 'UTC';
                                                   totals: AnalyticsTotals;
                                                   byModel: AnalyticsModelRow[];
                                                   byDay: AnalyticsDayRow[];
                                                 }

                                                 export interface AnalyticsExport {
                                                   filename: string;
                                                   csv: string;
                                                 }
                                                 """;
}
