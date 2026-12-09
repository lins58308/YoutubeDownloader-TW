# YoutubeDownloader 繁體中文版

<p align="center">
    <img src="favicon.png" alt="Icon" />
</p>

以 [Tyrrrz/YoutubeDownloader](https://github.com/Tyrrrz/YoutubeDownloader)（MIT 授權）為基礎、
由 **林上恩** 重新設計與擴充的 Windows 版 YouTube／影片下載工具，介面為繁體中文（台灣）。

![格式選擇](.assets/formats.png)

## 下載

到 [Releases](../../releases/latest) 下載：

| 檔案 | 說明 |
| --- | --- |
| `YoutubeDownloader-TW-v*-setup.msi` | 安裝版：免系統管理員權限，裝在 `%LOCALAPPDATA%\Programs`，有開始功能表與桌面捷徑 |
| `YoutubeDownloader-TW-v*-portable.zip` | 可攜版：解壓縮即可執行，設定與資料都留在資料夾裡，可放隨身碟 |
| `YoutubeDownloader-TW-ChromeExtension-v*.zip` | Chrome / Edge 擴充功能（安裝版、可攜版裡也都附了一份） |

FFmpeg、yt-dlp、gallery-dl、N_m3u8DL-RE 都已內建在 `YoutubeDownloader.exe` 裡，第一次開啟不用再下載任何東西；
就算不小心刪掉，下次開啟程式也會自動補回來。

## 功能

- 貼上影片、播放清單、頻道連結，或直接用關鍵字搜尋 YouTube
- 下載前可先預覽影片；可複選多種畫質／格式，字幕與多語音軌自動嵌入
- 播放清單整批下載（可在設定裡開關）
- 切分下載：每條串流同時開多條連線加速
- 內建瀏覽器（含廣告封鎖）：在網頁裡直接抓影片清單下載
- 其他網站：B 站、X、Vimeo、TikTok 等上千個網站，圖片相簿與 m3u8 串流；失敗時自動換下載引擎重試
- 在程式內登入 Google 帳號，下載需要登入才能看的影片
- Chrome / Edge 擴充功能：在瀏覽器一鍵把影片送到程式下載
- DaVinci Resolve Studio 面板：在 Resolve 裡貼上連結，影片或音軌直接擷取到專案的媒體池與時間軸

## 瀏覽器擴充功能

Chrome 線上應用程式商店與 Edge 附加元件商店都禁止「協助下載受著作權保護內容」的擴充，
所以請用「開發人員模式 → 載入未封裝項目（Edge：載入解壓縮）」安裝，
詳細步驟見 [ChromeExtension/README.txt](ChromeExtension/README.txt)，
或在程式裡按「設定 → 擴充功能與外掛 → 安裝說明」。

## DaVinci Resolve 面板

在 DaVinci Resolve Studio 裡直接下載、剪、放上時間軸（已在 Resolve Studio 21 測試；免費版沒有 Workflow Integrations，不能用）。

安裝（擇一，裝好後重新啟動 Resolve）：

- **單獨安裝**：執行 Release 裡的 `YoutubeDownloader-TW-v<版本>-DaVinciResolve-panel.msi`（需要系統管理員權限，自帶一份 YoutubeDownloader，不必另外安裝程式）
- **已經有程式**：按「設定 → 擴充功能與外掛 → DaVinci Resolve 面板 → 安裝」

在 Resolve 選「工作區 → Workflow Integrations → YoutubeDownloader」開啟，然後：

1. 貼上連結，選「影片」或「只要音軌」，按「下載」：檔案先放在**暫存**，還沒進專案
2. 預覽，要只用一段就按 **I**（入點）、**O**（出點）
3. 「放到播放頭」（選軌道；那裡已有素材就自動改放到上方的空軌）、「接在結尾」、「只加入媒體池」，
   或把素材**直接拖到時間軸上的任何位置**（有入點／出點時拖進去的就是那一段）
4. 關閉面板時，沒加入專案的暫存素材會刪除（會先問你）

- 加入專案時才把檔案存進素材資料夾：媒體池超過一半的素材在同一個資料夾時，存到那裡的 `YouTube` 資料夾；
  沒有這種多數時存到 `下載\YouTube\<專案名稱>`；也可以在面板上自己指定
- 影片為 H.264 + AAC 的 MP4，音軌為 AAC 的 M4A，Resolve 直接能讀，不需轉檔；匯入媒體池的「YouTube」資料夾
- 使用程式裡登入的 Google 帳號；YouTube 以外的網站也能用（由 yt-dlp 等引擎下載）

面板原始碼在 [ResolvePlugin/](ResolvePlugin/)。連接 Resolve 用的 `WorkflowIntegration.node` 屬於 Blackmagic Design，
不放在這個儲存庫裡，安裝時從你電腦上的 Resolve 複製過來。

## 自行建置

需要 Windows、[.NET 10 SDK](https://dotnet.microsoft.com/download) 與 WiX 5（打包安裝檔用）：

```powershell
dotnet tool install wix --version 5.0.2 --tool-path .tools
.tools\wix.exe extension add -g WixToolset.UI.wixext/5.0.2 WixToolset.Util.wixext/5.0.2
powershell -ExecutionPolicy Bypass -File build\package.ps1
```

輸出在 `dist\`。`build\package.ps1` 會從各專案的官方 GitHub Releases 下載 FFmpeg 與下載引擎並內建進 exe。

想讓「用 Chrome 登入（進階）」免填 Client ID，可在專案根目錄放一個 `GoogleOAuth.props`
（不會被提交到 Git）：

```xml
<Project>
  <PropertyGroup>
    <GoogleClientId>你的 Client ID</GoogleClientId>
    <GoogleClientSecret>你的 Client secret</GoogleClientSecret>
  </PropertyGroup>
</Project>
```

建置時會以 AES 加密後存進 exe，不會以明文出現。

## 使用須知

請只下載你有權下載的內容，並遵守 YouTube 與各網站的服務條款及當地著作權法。

## 授權

- 本版本的修改與新增內容 © 2026 林上恩
- 原專案 YoutubeDownloader © Oleksii Holub（Tyrrrz），MIT 授權；完整授權條款見 [License.txt](License.txt)
- 內建的第三方程式各自依其授權發布：
  [FFmpeg](https://ffmpeg.org/legal.html)（LGPL/GPL）、
  [yt-dlp](https://github.com/yt-dlp/yt-dlp)（Unlicense）、
  [gallery-dl](https://github.com/mikf/gallery-dl)（GPL-2.0）、
  [N_m3u8DL-RE](https://github.com/nilaoda/N_m3u8DL-RE)（MIT）
