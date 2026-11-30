# 网络路由基线（NETWORK_ROUTING_BASELINE）

> 切片：PR-NET-0（预研与决策）。对应决策：[ADR-0040](../ADR/0040-multi-source-routing-and-startup-probing.md)；任务拆分：[多源加速与启动自动测速任务清单](../plan/DSH_Mobile_多源加速与启动自动测速任务清单.md)。
> 日期：2026-11-29。工装：`tooling/net-probe-matrix.mjs`；原始数据：`artifacts/net-probe-2026-11-29.json`、HTTP 明细 CSV `docs/migration/parity/2026-11-29-local-net-probe.csv`。
> **范围限定**：全部数据来自**开发机（Ubuntu 26.10，家用/办公网络，Asia/Shanghai）**，不是手机、不是蜂窝网、不是 Android 17。真机数据见第 8 节「仍需真机」。按 AGENTS 规则 9，这里不得冒充真机证据。

---

## 0. 结论摘要（D1–D7）

| # | 问题 | 结论 | 证据强度 |
| --- | --- | --- | --- |
| D1 | 写 `/etc/npmrc` 有没有用？ | **不写**。npm 的 globalconfig 是 `$PREFIX/etc/npmrc`（guest 即 `/usr/local/etc/npmrc`）；pnpm 11.1.2 两者都不读。改用 host 写 `user-data` 文件 + PRoot 启动注入**路径** | 桌面实测（算法 + 模拟 prefix） |
| D2 | GitHub 探针打哪里？ | **不用通道清单**：`channel-stable` 当前 404（发布不存在），会把「未发布」误判成「网络不可达」。改用不可变 Release 里的 107 B `SHA256SUMS`，跟随 1 跳 302，HEAD 失败退 `GET Range: bytes=0-0` | 桌面实测 10/10 |
| D3 | 局域网 `http` 允许吗？ | **默认只允许 https**；RFC1918 明文的开关先做进策略（默认关），真机验证后再决定是否在 UI 暴露 | 未实测（只有推理） |
| D4 | 公益前缀反代能用吗？ | 本次 4 个候选里 **2 个可用**（gh-proxy.com、ghfast.top），1 个超时（ghproxy.net）、1 个不可用（ghproxy.cc）。结论：**内置清单为 0**，改为「用户显式添加的实验性预设」 | 桌面实测 10 样本 |
| D5 | npm 镜像的信任模型 | 镜像只加速传输；npm 包完整性来自镜像自己的元数据（可自洽投毒）。内置只放厂商镜像 + 自定义源二次确认 + 「仅官方源安装」开关 | 代码 + 协议事实 |
| D6 | 配置写哪？ | **不写层内 `/etc`**：npm 用 `NPM_CONFIG_GLOBALCONFIG` / `npm_config_userconfig` 指向 host 文件；git 用 `GIT_CONFIG_SYSTEM`。层更新后无需重同步 | 桌面实测 |
| D7 | 内置几个前缀？ | **0 个启用**；UI 提供「实验性常用前缀」（用户点选后仍需确认），失败即禁用，不静默改源 | 桌面实测 |

---

## 1. 测量环境与方法

| 项 | 值 |
| --- | --- |
| 主机 | Ubuntu 26.10（x86_64），Asia/Shanghai，家用/办公宽带上联 |
| Node / npm / pnpm / git | `22.23.3` / `10.9.9` / `11.1.2`（与 guest 同版本）/ `2.55.0` |
| 采样 | 每个目标 10 次，间隔 100 ms，**串行**（避免互相抢占） |
| 连接 | 每次请求独立连接（`agent: false`），不复用；测真实建连 + TLS + 首包 |
| 方法 | npm：`HEAD <registry>/@deepseek-ai%2Fdsh`，404/405/501 退 `HEAD /-/ping`，再退 `GET /-/ping` + `Range`；GitHub：`HEAD` 小资产，失败退 `GET + Range: bytes=0-0`，跟随至多 1 跳 302 |
| 判定 | 2xx（GitHub 允许 206）→ 非 `text/html` → 若有 `Content-Length` 必须 `> 0` |
| 凭据 | 不发送 `Authorization` / `Cookie`；UA 固定 `DshMobile-probe/1` |

**局限**：桌面 DNS/路由与手机不同；运营商劫持页、蜂窝 NAT、Android 明文策略、设备本地网络权限都不在此覆盖范围内。

复现：

```bash
node tooling/net-probe-matrix.mjs --samples 10 --interval 100 --json artifacts/net-probe-2026-11-29.json --csv docs/migration/parity/2026-11-29-local-net-probe.csv
```

---

## 2. npm 端点矩阵（2026-11-29，10 样本）

| 源 | 状态 | 方法 | Content-Type | Content-Length | p50 | p95 | 可达 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| registry.npmjs.org（官方） | 200 | HEAD packument | `application/json` | 无（chunked） | **1347 ms** | 2606 ms | 10/10 |
| registry.npmmirror.com | 200 | HEAD packument | `application/json; charset=utf-8` | 391868 | **121 ms** | 158 ms | 10/10 |
| mirrors.cloud.tencent.com/npm | 200 | HEAD packument | `application/json; charset=utf-8` | 470475–470716 | **308 ms** | 1187 ms | 10/10 |
| repo.huaweicloud.com/repository/npm | 200 | HEAD packument | `application/json;charset=UTF-8` | 无 | **125 ms** | 1260 ms | 10/10 |

观察：

1. 官方源在这个网络上 p50 **1.35 s**，是三个镜像的 4–11 倍——「跨境直连慢」在本机可复现。
2. 腾讯与华为的 p95（1187 / 1260 ms）明显高于 p50，抖动大；只有 npmmirror 的 p50/p95 都稳定（121 / 158 ms）。**说明单次测速不足以定胜负，必须保留回退链与 TTL 重测。**
3. **`/-/ping` 不可全信**：华为的 `/-/ping` 返回 `200 {"versions":""}`（一个空 packument），是「200 但语义可疑」的典型。用 packument `HEAD` 做主探针更接近真实安装路径（install 也要读 packument）。
4. 官方 packument HEAD 不带 `Content-Length` → 判定规则不能强制要求长度存在，只能「有则必须 > 0」。

---

## 3. GitHub 资产/前缀矩阵（2026-11-29，10 样本）

探测对象：`https://github.com/maiji1990/dsh_mobile/releases/download/runtime-0.2.1/SHA256SUMS`（107 B，不可变 Release）。

| 路由 | 状态 | 方法 | 跳转 | 最终主机 | Content-Type | 长度 | p50 | p95 | 可达 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 官方直连 | 206 | HEAD→GET Range | 1 | `release-assets.githubusercontent.com` | `application/octet-stream` | 1（Range） | **2341 ms** | 3868 ms | 10/10 |
| `https://gh-proxy.com/` + URL | 200 | HEAD | 0 | `gh-proxy.com` | `application/octet-stream` | 107 | **1018 ms** | 1280 ms | 10/10 |
| `https://ghfast.top/` + URL | 200 | HEAD | 0 | `ghfast.top` | `application/octet-stream` | 107 | **1463 ms** | 1916 ms | 10/10 |
| `https://ghproxy.net/` + URL | — | GET | 0 | `ghproxy.net` | — | — | — | — | **0/10**（全部超时） |
| `https://ghproxy.cc/` + URL | — | GET | 0 | — | — | — | — | — | 0/1（curl 直接失败，未纳入 10 样本） |

**关键事实（直接推翻方案稿的探针与判定）**：

1. 直连第一跳是 **302 + `Content-Type: text/html` + `Content-Length: 0`**；只看首跳会被「text/html」规则判死，必须跟随后用**最终响应**判定。
2. 302 目标是 **`release-assets.githubusercontent.com`**，不是文档/方案里写的 `objects.githubusercontent.com`。`MirrorBase` 无法表达这个跳转，路由策略必须允许「跟随后再做语义校验」，而不是要求镜像能复现跳转。
3. 前缀反代对 `HEAD` 行为不一致：gh-proxy / ghfast 直接 200 返回文件；ghproxy.net 连 HEAD 都不响应（本次 10/10 超时）。**探针必须支持 HEAD 失败后 `GET + Range` 回退**，否则会把可用节点判死。
4. 前缀返回的是 `200 + 完整长度`（不是 206），Range 也支持（`206 + 1 字节`）；下载器跨源续传时仍要按「新源是否 `Accept-Ranges` + 总长」判断，不能只看状态码。

---

## 4. 通道清单可用性（D2 的直接证据）

| 探针 | 结果 |
| --- | --- |
| `channel-preview/release-manifest.json` | 200（302 → `release-assets`，p50 2324 ms） |
| `channel-stable/release-manifest.json` | **404**（`content-type: application/json`，21 B） |

`channel-stable` release 当前不存在（只有 preview）。因此**任何「HEAD 通道清单」的探针都会在 stable 通道上恒定失败**，与网络质量无关。GitHub 探针目标必须与通道解耦。


---

## 5. npm 配置生效路径实验（D1）

方法：用 `env -i` 清空环境（本机 shell 自带 `npm_config_*`，否则结论会被污染），并用**复制出的 node 前缀**模拟 guest 的 `/usr/local`。

| 实验 | 结果 |
| --- | --- |
| 默认 `npm config get globalconfig`（本机 prefix） | `<prefix>/etc/npmrc` |
| 模拟 prefix：`<tmp>/usr/local/bin/node` | `npm config get globalconfig` = `<tmp>/usr/local/etc/npmrc`；在该文件写 `registry=...` 后被读取 ✔ |
| `NPM_CONFIG_GLOBALCONFIG=<file>` | npm 读取该文件；`npm config get globalconfig` 显示该路径 ✔ |
| 用户 `~/.npmrc` 与 globalconfig 同时存在 | **用户文件优先** ✔ |
| `NPM_CONFIG_REGISTRY` 环境变量 | **高于**两个文件（env > user > global）✔ |
| pnpm 11.1.2 + `<prefix>/etc/npmrc` | **忽略**（仍为官方源）✘ |
| pnpm + `NPM_CONFIG_GLOBALCONFIG` | **忽略** ✘ |
| pnpm + `pnpm config set --global` | 同进程内 `get` 生效，但持久化文件位置未在沙箱内定位（临时目录每次运行被清理）⚠ |
| pnpm + `~/.npmrc` | 读取 ✔ |
| pnpm + `npm_config_userconfig=<file>` | 读取 ✔（替换用户配置路径） |
| pnpm：`~/.npmrc` vs `npm_config_registry` | **`~/.npmrc` 优先**（env 反而更低） |

**结论 D1**：

- npm 的配置可用「路径型 env」热切换（`NPM_CONFIG_GLOBALCONFIG`），且用户 `~/.npmrc` 仍然优先。
- pnpm 没有等价的「全局配置路径」机制；唯一可热切换的注入点是 `npm_config_userconfig`，但它会**替换**用户配置路径。
- 因此 ADR-0040 决策 6 改为：
  - 无 `<rootfs>/root/.npmrc`：注入 `npm_config_userconfig=<managed npmrc>` → npm 与 pnpm 都热生效；
  - 有：注入 `NPM_CONFIG_GLOBALCONFIG=<managed npmrc>` + 启动时快照的 `npm_config_registry` → npm 热、用户配置优先；pnpm 跟随用户配置，镜像变更需重启（UI 明示「插件安装需重启 DSH」）。

---

## 6. git 配置实验（D6）

| 实验 | 结果 |
| --- | --- |
| `GIT_CONFIG_SYSTEM=<file>` + `[url "https://p/https://github.com/"] insteadOf` | `git config --get-all url.<p>.insteadOf` = `https://github.com/`；`--show-origin` 显示该文件 ✔ |
| 同一文件 `[include] path=<base gitconfig>` | 原系统配置被保留（`core.editor` 可读）✔ |
| `~/.gitconfig` 同时存在 | 用户配置照常生效（`user.name`、用户自己的 insteadOf 都在）✔ |
| 配置文件为空 | 等价直连（查询返回空，不报错）✔ |
| include 指向不存在的文件 | 被容忍，不阻断 ✔ |

**结论 D6**：用 `GIT_CONFIG_SYSTEM` 指向 host 侧受管文件即可热生效；**不需要**改 `<rootfs>/etc/gitconfig`，层更新后也不需要重同步（文件在 `user-data`，层替换不影响）。需要设备确认 base 层 git ≥ 2.32（`GIT_CONFIG_SYSTEM` 的引入版本）。

---

## 7. 设计修订（相对 ADR-0040 初稿与方案稿）

1. **guest 配置不再写 `/etc`**（删掉原 N-NET2-05/06 的「原子写 /etc + 层更新后重同步」）：改成 `user-data/.dsh/dshmobile/network/{npmrc,gitconfig}` + PRoot 启动注入路径；npm/git 都热，层更新零影响。
2. **GitHub 探针目标**改为固定小资产；判定用最终响应；302 主机更正为 `release-assets.githubusercontent.com`。
3. **内置前缀为 0**：只保留「官方直连」，其余由用户显式添加；UI 的「实验性常用前缀」列表带风险文案。
4. **探针必须支持 HEAD→GET Range 回退**（前缀反代行为不一致，实测 ghproxy.net 就是反例）。
5. **清单镜像降级为「不做」**（PR-NET-2 的 N-NET2-04 移除）：清单仅 1.1 KB，github.com 失败时已有 `api.github.com` 兜底；再加一条会引入「镜像清单 + 验签」的额外失败面，收益不足。
6. `/-/ping` 不再作为唯一判据：优先 packument `HEAD`（真实安装路径），`/-/ping` 只做回退。

---

## 7.1 实现进度（2026-11-29）

PR-NET-1 把策略落到 `DshMobile.Core.Network`（模型 / 路由 / 排序）与 `DshMobile.Runtime.Network`（配置存储 / handler 工厂 / 探针 / 择优状态机）；PR-NET-2 让 `ArtifactDownloader` 接受 `ISourceChainProvider`（跨源续传 + 聚合错误），并由 `GuestNetworkConfigSync` 写 `user-data` 受管文件、`ProotCommandBuilder` / `TerminalCommandBuilder` / `DshHostOptions` 注入环境。PR-NET-3 已把选源服务接入下载器（DI 解析 `ISourceChainProvider`），并由 `NetworkSettingsCoordinator` 在启动前 1.5 s 内取排名、写受管文件；PR-NET-4 完成 XML 设置页 / 自定义源抽屉。**2026-11-30 真机核心路径已验**（PTP-AN10 / Android 17）：冷启动与手动测速、npmmirror 胜出、gh-proxy 反代 889 ms 接管 GitHub、死源 `PROBE_DNS` 拒绝、Wi-Fi 切换触发 network-change、guest npmrc/gitconfig 与 DSH env 生效；最后两处修复未复测。详见 [真机记录](../migration/parity/2026-11-30-PTP-AN10-A17-network-multisource.md)。

---

## 8. 仍需真机（AGENTS 规则 9：没有证据就写没有）

| # | 待验证 | 判定标准 | 归属 |
| --- | --- | --- | --- |
| 1 | guest 内 `npm config get registry` 是否反映注入的 `npm_config_userconfig` | 回读值 = 选中的镜像；`npm config get globalconfig` 显示受管路径 | PR-NET-2/3 |
| 2 | 「用户已有 `~/.npmrc`」分支：npm 热、pnpm 需重启 | 改动后 npm 立即变；pnpm 在重启 DSH 后变 | PR-NET-3 |
| 3 | base 层 git 支持 `GIT_CONFIG_SYSTEM` | `git --version` 不低于 2.32；`git config --list --show-origin` 含受管文件 | PR-NET-2 |
| 4 | .NET HttpClient 能否明文访问局域网（NSC 关闭明文） | 能 / 不能，附 logcat | PR-NET-3（D3） |
| 5 | Android 17 `ACCESS_LOCAL_NETWORK` 未授权时连局域网镜像 | 明确错误码，不是超时 | PR-NET-3 |
| 6 | 冷启动首帧无回归 | `startup-perf` 10 次配对 P50 漂移小于 2% | PR-NET-3 |
| 7 | Wi-Fi 与 5G 切换后 guest 配置热生效 | 1.5 s 防抖后 `npm config get registry` / `git config --list` 立即反映 | PR-NET-3 |

---

## 9. 附：本次使用的命令

```bash
# 1) 矩阵（可复现）
node tooling/net-probe-matrix.mjs --samples 10 --interval 100 --only npm-npmmirror,gh-official

# 2) npm 前缀推导（模拟 guest）
mkdir -p /tmp/np/usr/local/bin /tmp/np/usr/local/etc
ln "$(command -v node)" /tmp/np/usr/local/bin/node
printf 'registry=https://registry.npmmirror.com/\n' > /tmp/np/usr/local/etc/npmrc
env -i PATH=/tmp/np/usr/local/bin:/usr/bin:/bin HOME=/tmp/np /tmp/np/usr/local/bin/node "$npm_execpath" config get registry

# 3) git 系统配置注入
printf '[url "https://gh-proxy.com/https://github.com/"]\n\tinsteadOf = https://github.com/\n' > /tmp/managed.gitconfig
GIT_CONFIG_SYSTEM=/tmp/managed.gitconfig git config --get-all 'url.https://gh-proxy.com/https://github.com/.insteadOf'
```
