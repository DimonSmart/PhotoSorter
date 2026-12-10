# Stage 1 implementation report (verification pending)

This is an implementation report, not a normative product specification. Intent documents are unchanged.

## Direct dependencies
| Package | Old | New |
|---|---|---|
| DimonSmart.FileByContentComparer | 2.2.4 | 2.2.4 |
| FFMediaToolkit | 4.5.1 | 4.5.1 |
| FluentAssertions | 7.0.0 | 7.2.0 |
| Functional.Maybe | 2.0.20 | 2.0.20 |
| MetadataExtractor | 2.8.1 | 2.10.0 |
| Microsoft.AspNetCore.Components.WebAssembly | 9.0.0 | 10.0.16 |
| Microsoft.AspNetCore.Components.WebAssembly.DevServer | 9.0.0 | 10.0.16 |
| Microsoft.AspNetCore.Components.WebAssembly.Server | 9.0.0 | 10.0.16 |
| Microsoft.AspNetCore.Components.WebView.WindowsForms | 9.0.12 | 10.0.120 |
| Microsoft.Extensions.Hosting | 9.0.0 | 10.0.16 |
| Microsoft.Extensions.Logging.Console | 9.0.0 | 10.0.16 |
| Microsoft.NET.Test.Sdk | 17.12.0 | 18.0.1 |
| MudBlazor | 6.0.2 | 6.0.2 |
| Radzen.Blazor | 4.4.2 | 4.4.2 |
| ResultMonad | 1.0.1 | 1.0.1 |
| System.IO.Abstractions | 21.1.7 | 22.3.0 |
| Xunit.DependencyInjection | 10.4.0 | 10.4.2 |
| coverlet.collector | 6.0.2 | 6.0.4 |
| xunit.v3 | 2.0.1 | 2.0.3 |
| xunit.runner.visualstudio | — | 3.1.5 |
| Microsoft.Extensions.Validation (explicit override) | 10.0.0 (transitive) | 10.0.16 |
| System.Linq.Dynamic.Core (explicit override) | 1.2.22 (transitive) | 1.6.10 |

FFMediaToolkit stays pinned at 4.5.1. The first CI run proved it requires FFmpeg 6.x, not the previously committed FFmpeg 5.x. The old DLLs are removed from the current source tree. Windows builds restore an LGPL shared FFmpeg 6.1.3 distribution from a fixed release URL, verified by SHA-256 (publisher and WinGet manifest agree). Full native redistribution/license and security review remains pending. MudBlazor and Radzen remain unchanged to avoid a major legacy UI migration; FluentAssertions stays on the 7.x license line (8.x has commercial licensing restrictions). Xunit.DependencyInjection 10.4.2 specifies xunit.v3.extensibility.core >=2.0.0 and <3.0.0. DimonSmart.FileByContentComparer remains at 2.2.4. Functional.Maybe and ResultMonad remain pending comprehensive usage and license review. No package is claimed removed. Added the VSTest adapter explicitly and require nonzero test discovery (at least 15 cases). MetadataExtractor 2.10.0 exposes offset-aware API for stage 2, but date selection is deliberately unchanged.

## Verification
Local SDK and network access to clone/restore were unavailable. CI runs an original Windows baseline on 223abc4fbefc948faf93c5d91218f4d8e5c43371 before the migrated matrix (baseline failure is reported but does not prevent migration verification). See Actions for baseline XML, migrated TRX results and transitive package/audit inventories. No clean security audit or successful build is claimed before actual CI results. Full dependency license review and native redistribution obligations remain open.

### First CI run (48606977714)
- Original baseline: 12 passed, 1 skipped.
- Windows: full solution built, 14 tests passed, video test failed because FFMediaToolkit requires FFmpeg 6.x; CLI smoke did not run.
- Linux: build and CLI smoke passed, 14 tests passed, 1 platform skip.
- macOS: cancelled, no result.
- Windows audit found GHSA-rqwp-67g9-2w53 (Microsoft.Extensions.Validation 10.0.0) and GHSA-4cv2-4hjh-77rx / GHSA-w65q-jcmv-28gj (System.Linq.Dynamic.Core 1.2.22). Added explicit central version overrides, 10.0.16 and 1.6.10 respectively. Re-audit and legacy UI runtime compatibility pending.
- Fixed legacy server nullable RequestId warning.

## Known Intent gaps deferred
- IDD-0004 date semantics: legacy first-match EXIF, generic DateTime parsing, missing offset provenance and candidate details.
- IDD-0002 preview lacks a durable conflict-resolved plan and can recalculate the destination at execution; CLI TestOnly is non-mutating but does not expose the complete plan.
- IDD-0001 pattern/culture and conflict behavior still need full product verification; existing rules were not rewritten.
- IDD-0003 and IDD-0005: Uno workbench and Dates tab are future stages.

## Definition of Done
Implemented in code: eight net10 TFMs; global.json; CPM; audit enabled; portable engine/CLI TFMs; retained graphical projects; application-relative lazy FFmpeg configuration; safe Help default; compatible configuration keys; portable test fixtures; disposable copy/move and CLI smoke checks; three-OS CI workflow; README; unchanged Intent.

Pending execution/evidence: dependency/API/license compatibility and security report; repeat full Windows build and Linux build after fixes; macOS build; migration warning review; Windows native video result; successful applicable tests; skip verification; smoke results; successful CI. Native package provenance and cross-platform video remain open. No completed DoD is asserted until these are verified.
