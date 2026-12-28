# RevitAgent

[English](README.md) (bản gốc, có giá trị chính thức; bản tiếng Việt này chỉ là bản dịch hỗ trợ)

> Lưu ý: README tiếng Anh là bản chuẩn. Nếu hai bản khác nhau, theo bản tiếng Anh.

**Cổng MCP cho phép bất kỳ AI agent nào điều khiển Autodesk Revit (2022-2026) và các add-in đi kèm, không cần mã nguồn của chúng.**
Bật dashboard (hoặc để AI client tự bật). Mọi agent hỗ trợ MCP, như Claude Code, Claude Desktop, Cursor (Grok Build) hay Antigravity,
đều có thể quan sát Revit, thao tác như người dùng, đọc model để kiểm chứng kết quả, rồi chạy theo kịch bản hoặc tự xoay xở.

## Tính năng chính

- **Không phụ thuộc agent:** MCP thuần qua stdio; luật an toàn nằm ở gateway chứ không ở client.
- **Chạy với mọi bản Revit và mọi add-in:** tầng UI Automation không cần cài gì vào Revit; add-in Bridge tuỳ chọn bổ sung đọc và sửa model ở mức API, cùng ribbon của mọi add-in.
- **Tool trước, giao diện sau:** một số ít tool tổng quát sửa model qua Revit API (sửa giá trị, tạo mới, dời/copy/xoay/xoá, chỉnh view, True North, tạo dự án mới, lưu, xuất file), chỉ trên bản sao sandbox và tự hoàn tác khi có lỗi. Giao diện chỉ dùng cho việc chưa có tool.
- **Hệ thống nối liền:** ống nước, ống gió, máng cáp, ống luồn dây cùng phụ kiện; ống lồng và giá treo đặt theo quy tắc; mạch điện. Xem [Dựng và kiểm tra được gì](#dựng-và-kiểm-tra-được-gì).
- **Kiểm tra bằng số đo:** đầu hở, mối nối, va chạm, chỗ xuyên thiếu lỗ mở, tầng, so với yêu cầu ban đầu, và chấm LOD theo quy tắc riêng.
- **Quan sát, hành động, kiểm chứng:** ảnh chụp/snapshot UI, dò hộp thoại, đọc model/schedule để kiểm tra kết quả thao tác UI.
- **An toàn mặc định:** các tool chỉ mở và sửa bản sao trong sandbox, không động tới bản gốc; hộp thoại cần người quyết thì AI không bao giờ tự trả lời.
- **Kịch bản và macro:** kịch bản là một thư mục có `scenario.yaml` do gateway chạy; macro là công thức đã kiểm chứng, truy cập qua hai tool.
- **Ghi và phát lại:** ghi một lần AI giải, phát lại không cần AI.
- **Bề mặt tool nhỏ cho model nhỏ:** 78 tool; profile `core` mặc định chỉ liệt kê 31.
- **Có audit:** mọi lời gọi tool đều được ghi; bằng chứng của mỗi lần chạy nằm trong run store.

## Dựng và kiểm tra được gì

Các việc này cần có Bridge. Mọi thay đổi nằm trên bản sao sandbox. Kiểm tra thì chỉ đọc, nên chạy được cả trên model bạn đang mở.

| Việc | Tool làm được gì |
|---|---|
| Dự án mới | Tạo từ template của Revit, lưu trong sandbox (`doc_new`). |
| Công trình | Tầng, lưới trục, tường, sàn, mái, trần, cầu thang, lan can, cửa đi, cửa sổ, phòng, lỗ mở, kích thước, tag, sheet (`model_create_elements`). `family_search` tìm family phù hợp trong model, thư mục của bạn và thư viện của Revit. |
| Hệ MEP nối liền | Tuyến ống nước, ống gió, máng cáp, ống luồn dây cùng co, tê, chữ thập, côn thu, van, nắp bịt và bảo ôn. Kết quả nêu rõ mọi đầu còn hở. |
| Ống lồng và giá treo | Đặt dọc tuyến theo quy tắc: khe hở, cỡ, khoảng cách. Các tuyến chạy song song có thể dùng chung một giá treo. Khi không có family giá treo, AI có thể vẽ khối tạm và ghi rõ đó là khối tạm. |
| Mạch điện | Đưa ổ cắm, đèn, thiết bị vào mạch của một tủ điện; tạo hệ phân phối điện (distribution system) từ các mức điện áp. Tủ điện, hệ phân phối và thiết bị phải cùng điện áp. |
| View | Vùng cắt (crop), section box, tỉ lệ, view template, ẩn hiện category, đầu lưới trục, vị trí trên sheet; sửa nhiều view trong một lần gọi (`view_change`). |
| Bảng thống kê (schedule) | Cột, bộ lọc, nhóm và tổng, đặt được lên sheet. |
| Kiểm tra | `model_check` tìm đầu hở, mối nối sai, phần tử trùng, va chạm, tuyến xuyên tường, sàn, dầm mà không có lỗ mở, phần tử không có host hoặc nằm xa tầng của nó. Nó cũng kiểm tra quy tắc riêng của bạn và so model với danh sách dùng để dựng. |
| LOD | `model_check` chấm phần tử ở mức 200, 300 hoặc 350 theo [quy tắc riêng của nó](docs/agent-guide/tool-catalog.md#model_check). Đây không phải chứng nhận và không thay cho yêu cầu LOD trong hợp đồng. |

**Chưa làm được:** không tool nào tạo được hệ công tắc (switch system, vì Revit API không cho), dây điện, cốt thép hay liên kết thép. Cốt thép chỉ làm được ở mức Tự động, bằng script do AI tự viết. Ở mức An toàn, AI dừng lại và nói rõ thiếu gì (xem [Nguyên tắc an toàn](#nguyên-tắc-an-toàn), mục 5).

Mới chạy thử trực tiếp trên Revit 2024. Mạch điện, giá treo dùng chung, thứ tự nối khối và các quy tắc đo của LOD 350 còn mới: đến nay chỉ mới thử trên các dự án thử và một ngôi nhà mẫu.

## Cách hoạt động

```
AI client --stdio MCP--> RevitAgent.Shim --\\.\pipe\revitagent-mcp--> RevitAgent.Host (dashboard WPF + gateway)
                         (hoặc --headless: gateway chạy ngay trong Shim)
                                                    |
        Tầng UI (mọi Revit, không cần cài gì)       |   Tầng API (add-in Bridge, pipe revitagent-bridge-<pid>)
        UI Automation ngoài tiến trình,             |   đọc và sửa model, schedule, ribbon của MỌI add-in,
        ảnh chụp, dò hộp thoại Win32                |   PostCommand, mở/lưu/xuất/đóng tài liệu sandbox
```

| Project | Vai trò |
|---|---|
| `src/RevitAgent.Shim` | Điểm vào MCP stdio cho client; chuyển tiếp tới Host hoặc chạy gateway headless. |
| `src/RevitAgent.Host` | Dashboard WPF (AI đang làm gì, các lần chạy, nhật ký, cài đặt) và gateway. |
| `src/RevitAgent.Core` | Logic gateway: tool, policy, UI automation, xử lý tiến trình/hộp thoại Revit, sandbox, kịch bản, macro. |
| `src/RevitAgent.Bridge` | Add-in chạy trong Revit, mỗi năm Revit một bản build (net48 cho 2022-2024, net8 cho 2025-2026). |
| `src/RevitAgent.Contracts` | Hằng số và mã wire dùng chung (netstandard2.0). |
| `tools/RevitAgent.E2E` | Bộ kiểm thử đầu-cuối trên Revit thật; bằng chứng ghi vào `runs` trong thư mục dữ liệu. |

## Cài đặt

**Mới dùng lần đầu? [Trang hướng dẫn](https://khuongvnn-dev.github.io/RevitAgent/) chỉ từng bước, có hình.**

Cần Windows và Revit 2022-2026.

1. Tải và chạy [RevitAgentApp-win-Setup.exe](https://github.com/khuongvnn-dev/RevitAgent/releases/download/early-access/RevitAgentApp-win-Setup.exe), bản Pre mới nhất (chưa có bản Stable). Không cần quyền quản trị (administrator). Windows có thể cảnh báo vì tệp chưa được ký số.
2. Trên dashboard, bấm *Cài Bridge* cho bản Revit của bạn (Cài đặt, Revit và Bridge). Nếu Revit đang mở thì mở lại. Nếu Revit hỏi về add-in *RevitAgent Bridge*, chọn *Always Load*. Sau mỗi lần cập nhật, Revit hỏi lại một lần.
3. Bấm *Kết nối AI* và làm theo hướng dẫn.

- **Cập nhật:** RevitAgent tìm bản mới khi khởi động và mỗi ngày một lần, rồi cài khi bạn đóng nó. Các Bridge do nó cài được cập nhật cùng, và dùng được sau khi mở lại Revit.
- **Stable và Pre:** *0.0.1 Stable* là bản chính thức. *0.0.1 Pre 3* là bản thử thứ ba trước khi ra bản đó: có tính năng mới sớm hơn, có thể còn lỗi. Muốn nhận bản Pre, bật *Nhận bản Pre* trong *Giới thiệu*.
- **Báo lỗi:** tạo một tệp zip trên máy bạn và không gửi đi đâu cả. *Nhật ký đầy đủ* và *Lần chạy lỗi gần nhất* có tên tệp và tên dự án của bạn; lần chạy còn có chữ đã gõ và ảnh chụp Revit. [Trang Issues](https://github.com/khuongvnn-dev/RevitAgent/issues) là công khai: ai cũng đọc được bài và tải được tệp bạn gắn.

## Tự build từ mã nguồn

Cần Windows, .NET 10 SDK (thêm .NET 8 SDK để build Bridge cho Revit 2025/2026) và Revit 2022-2026.

```powershell
dotnet build RevitAgent.slnx -c Debug
dotnet test tests\RevitAgent.Tests\RevitAgent.Tests.csproj     # test UI/hộp thoại cần desktop đã mở khoá
src\RevitAgent.Host\bin\Debug\net10.0-windows\RevitAgent.Host.exe   # dashboard: cài Bridge, xem Revit, kết nối AI
```

1. **Cài Bridge (tuỳ chọn nhưng nên làm):** nút *Cài Bridge* trên dashboard (Cài đặt, Revit và Bridge), hoặc tool `bridge_install`. Build đủ các năm bằng `scripts\build-bridge.ps1`. Revit đang mở phải khởi động lại.
2. **Kết nối AI client:** mọi client chạy Shim qua stdio, ví dụ

   ```powershell
   claude mcp add revitagent -- <repo>\src\RevitAgent.Shim\bin\Debug\net10.0-windows\RevitAgent.Shim.exe --profile core
   ```

   Cấu hình cho Claude Code, Claude Desktop, Cursor (Grok Build), Antigravity (agy), Codex CLI, client MCP khác và model mở, cùng cách chọn profile theo model: mục 1 của [docs/agent-guide/README.md](docs/agent-guide/README.md).
3. **Profile tool:** `--profile core|full` (hoặc biến môi trường `REVITAGENT_PROFILE`; mặc định `core`). `core` liệt kê 31 tool, `full` liệt kê cả 78. Gọi thẳng một tool ngoài profile sẽ bị từ chối (`NOT_FOUND`); macro và kịch bản vẫn dùng được các tool đó ở bên trong.
4. **Nghiệm thu trên Revit thật:** mở Revit 2024, rồi `powershell -ExecutionPolicy Bypass -File scripts\acceptance.ps1`.

## Nhóm tool

| Nhóm | Tool | Dùng để |
|---|---|---|
| `gateway_*`, `bridge_*` | gateway_get_info; bridge_status, list_installs, install, uninstall | Tự mô tả gateway, cài Bridge cho từng năm Revit. |
| `revit_*` | list_installed, list_instances, launch, close, get_state, wait_ready, list_dialogs, handle_dialog | Tìm, mở, đóng Revit; cổng "sẵn sàng"; hộp thoại. |
| `ui_*` | list_windows, snapshot, find, inspect, click, type, select, toggle, expand, keys, scroll, wait, expect, read_table, screenshot, run_script | Điều khiển Revit và cửa sổ add-in. |
| `doc_*`, `model_*`, `schedule_*`, `view_*`, `selection_*` | doc_info, doc_open, doc_close, model_query_elements, model_get_element, model_check, schedule_read, view_export_image, ... | Đọc và kiểm tra model qua Bridge. |
| `model_*`, `view_*`, `project_*`, `doc_*`, `schedule_*` (sửa) | model_set_values, model_create_elements, model_transform_elements, view_change, project_set_position, doc_new, doc_save, doc_export, schedule_create | Sửa, lưu, xuất model qua Revit API; chỉ sửa trên bản sao sandbox, lỗi thì hoàn tác tất cả. |
| `family_*` | search, load_online | Tìm family phù hợp: model đang mở, thư mục `.rfa`, tệp model; thư viện trên mạng của Autodesk chỉ khi chủ máy bật. |
| `ribbon_list_items`, `command_post` | | Thấy và chạy nút ribbon của bất kỳ add-in nào. |
| `sandbox_*` | create_run, copy_model, list_runs | Bản sao model kèm băm SHA-256 chứng minh bản gốc không đổi. |
| `scenario_*`, `recorder_*` | validate, run, list_runs; start, stop, export | Kịch bản có kiểm tra và báo cáo; ghi và phát lại. |
| `macro_list`, `macro_run` | `create-schedule`, `run-addin-command`, `run-revit-command`, `read-schedule` có sẵn | Công thức nhiều bước đã kiểm chứng ([macros](docs/agent-guide/macros.md)). |
| `human_ask` | | Hỏi chủ máy qua Telegram bằng nút bấm và chờ trả lời. Script và agent không dùng MCP thì gọi `RevitAgent.Shim.exe ask` ([hướng dẫn](docs/agent-guide/README.md#ask-the-owner)). |

Bảng chỉ nêu các nhóm chính. Danh mục đầy đủ 78 tool: [docs/agent-guide/tool-catalog.md](docs/agent-guide/tool-catalog.md).

## Nguyên tắc an toàn

Do gateway thực thi, đúng cho mọi client:

1. **Hộp thoại cần người quyết thì AI không bao giờ tự trả lời:** bảo mật, add-in chưa ký, license, khôi phục, xoá/ghi đè đều trả `PERMISSION_DENIED`. Chỉ có các ngoại lệ đã ghi tài liệu:
   - Với Revit **do gateway tự mở**, hộp thoại "Security - Unsigned Add-In" được trả lời theo danh sách add-in được phép của chủ máy (sửa ở dashboard): có trong danh sách thì `Load Once`, ngoài danh sách thì `Do Not Load`, không bao giờ `Always Load`. AI không có tool nào sửa danh sách; mỗi lần bấm đều được audit kèm ảnh chụp.
   - Gateway có thể tự đóng an toàn các hộp thoại vô hại đang chặn chính thao tác của nó trong Revit do nó mở (xem [revit-process-and-dialogs.md](docs/agent-guide/revit-process-and-dialogs.md)).
   - Tuỳ chọn: khi chạy không người trực, hộp thoại bị cấm có thể được chuyển cho chủ máy, người này chọn nút.
   - Kiểm tra an toàn hộp thoại chỉ nhận biết Revit tiếng Anh và tiếng Việt; hộp thoại ở ngôn ngữ giao diện khác để người trả lời.
2. **Chỉ đóng/kill Revit do gateway mở.** Đóng Revit của chính người dùng cần chủ máy duyệt (dashboard hoặc Telegram) và chỉ đóng nhẹ nhàng: gửi một yêu cầu đóng, hộp thoại lưu của Revit để người dùng trả lời, không bao giờ kill. Với Revit của chính người dùng, AI luôn được đọc, nhưng chỉ được thao tác (click, gõ, chạy lệnh, mở/đóng tài liệu) sau khi chủ máy bấm **"Cho AI thao tác"** ở Revit đó trên dashboard. Quyền này có thời hạn, chỉ lưu trong bộ nhớ Host, thu hồi được bất cứ lúc nào, và mỗi lần dùng đều được audit.
   - Thao tác giao diện (`ui_*`, script, `revit_handle_dialog`) chỉ tới Revit và các ứng dụng chủ máy liệt kê trong cài đặt dashboard, không bao giờ tới dashboard RevitAgent hay tiến trình khác của gateway; đọc mọi cửa sổ vẫn được.
3. **Model chỉ mở từ sandbox** (`runs` trong thư mục dữ liệu chọn ở Cài đặt, mặc định `%LOCALAPPDATA%\RevitAgent\runs`) và không bao giờ lưu đè bản gốc. Trong Revit do gateway mở, Bridge huỷ mọi lần lưu ra ngoài sandbox và mọi lần đồng bộ với central; bản sao workshared luôn được mở tách khỏi central.
   - Rủi ro còn lại: chỉ Bridge mới huỷ được việc lưu, nên Revit chưa có Bridge không có lớp chặn này trước thao tác giao diện. Trong Revit của chính người dùng khi đã bấm "Cho AI thao tác", đó là phiên làm việc của người dùng, nên thao tác giao diện (ví dụ Ctrl+S) vẫn có thể lưu model đang mở ở đó.
4. **Mọi lời gọi tool đều được audit** (`%LOCALAPPDATA%\RevitAgent\audit\*.jsonl`); trần quyền (Read/Interact/Write/Admin) chỉnh ở dashboard.
5. **Hai mức, chỉ chủ máy đổi được** ([ADR-007](docs/architecture/decisions/adr-007-safety-levels.md)). Không có tool nào chạy mã tuỳ ý. Khác nhau ở các công cụ script có sẵn trong Revit:
   - **An toàn** (mặc định): Dynamo, macro, Python và Add-In Manager bị từ chối, và tool luôn chỉ sửa trên bản sao. Khi không tool nào làm được việc, agent dừng lại và nói rõ thiếu gì.
   - **Tự động**: agent được tự tìm cách, kể cả dùng Dynamo, macro và script. Chủ máy bật trên dashboard trong 1, 4 hoặc 12 giờ; mức này tự hết khi hết giờ hoặc khi khởi động lại. Nguyên tắc 1 vẫn giữ nguyên.
   - Rủi ro còn lại: công cụ script được nhận ra theo tên, nên add-in lạ có ô chạy script sẽ không bị nhận ra. Ở mức Tự động, script có quyền Windows của bạn, và các nguyên tắc 2-4 không áp được lên nó.
6. **Cài Bridge cần chủ máy duyệt.** `bridge_install` ghi manifest của add-in và ghi AddInId của Bridge vào khoá registry CodeSigning theo người dùng của Revit. Revit 2024 vẫn hỏi một lần cho mỗi bản Bridge mới khi bạn tự mở Revit: chọn *Always Load*. Việc cài cần chủ máy duyệt, và `bridge_uninstall` xoá mục tin cậy đó. Sau khi cập nhật, RevitAgent thay các Bridge do chính nó cài bằng bản build mới mà không hỏi lại. Nó không bao giờ thêm Bridge vào bản Revit chưa có, và không đụng tới Bridge cài từ nơi khác.
7. **Cổng AI đã tắt thì vẫn tắt**, kể cả sau khi khởi động lại, cho tới khi chủ máy mở. Giới hạn của chủ máy cũng có hiệu lực khi gateway chạy không có dashboard (`--headless`).

## Tài liệu

| Ở đâu | Nội dung |
|---|---|
| [docs/README.md](docs/README.md) | Mục lục. |
| [docs/agent-guide/](docs/agent-guide/README.md) | Cho AI agent và người viết kịch bản: kết nối client, recipes, UI automation, hộp thoại, kịch bản, macro. |
| [docs/architecture/decisions/](docs/architecture/decisions/) | Các quyết định kiến trúc (ADR). |
| [docs/components/bridge-v2.md](docs/components/bridge-v2.md) | Add-in Bridge. |
| [docs/contributing/](docs/contributing/index.md) | Quy tắc Git, code, test, PR. |
| [examples/scenarios/](examples/scenarios/README.md) | Kịch bản mẫu. |

## Trạng thái

Đã kiểm chứng trực tiếp trên Revit 2024.3 với Claude Code (Haiku và Opus, 2026-11-26) và Antigravity CLI (Gemini Helium, 2026-12-25: dựng một ngôi nhà hai tầng có vườn và nội thất từ mô tả JSON trong 12 phút).
Bản phát hành sớm, chỉ chạy trên Windows. Đã chạy thử trực tiếp trên Revit 2024.3; Bridge build được cho Revit 2022-2026.

Bridge biên dịch với các gói NuGet reference-assembly của cộng đồng `Nice3point.Revit.Api.*`, nên build không cần cài Revit, và không có DLL nào của Autodesk được đóng kèm trong repo hay trong kết quả build.

## Giấy phép

Giấy phép: [MIT](LICENSE). Gói bên thứ ba: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Báo lỗi bảo mật: [SECURITY.md](SECURITY.md). Đóng góp: [CONTRIBUTING.md](CONTRIBUTING.md).

## Nhãn hiệu

Autodesk và Revit là nhãn hiệu đã đăng ký của Autodesk, Inc. RevitAgent là dự án độc lập, không liên kết, tài trợ hay được Autodesk chứng thực.
