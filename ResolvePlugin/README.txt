YoutubeDownloader 繁體中文版 — DaVinci Resolve Studio 面板
============================================================

在 DaVinci Resolve Studio 裡貼上連結，把影片或只有音軌直接擷取到專案的媒體池與時間軸。

安裝
  在 YoutubeDownloader 按「設定 → 擴充功能與外掛 → DaVinci Resolve 面板 → 安裝」，
  再重新啟動 DaVinci Resolve。之後從「工作區 → Workflow Integrations → YoutubeDownloader」開啟。
  （Workflow Integrations 只有 Studio 版有，免費版不能用。）

使用
  1. 貼上 YouTube 或其他網站的連結
  2. 選「影片」或「只要音軌」
  3. 按「擷取到專案」：下載完會自動匯入媒體池的「YouTube」資料夾
  左邊列出這個專案擷取過的素材，點一下可預覽；右邊的按鈕可「加入媒體池」、「加到時間軸」或「只取音軌」。

格式
  影片：H.264 + AAC 的 MP4；音軌：AAC 的 M4A。Resolve 直接就能讀，不需轉檔。
  檔案存在「影片\YoutubeDownloader\Resolve\<專案名稱>」。

需要
  YoutubeDownloader 2.1.0 以上（面板透過它下載，會用到程式裡登入的 Google 帳號）。
  面板會從 ytdl-tw 連結的登錄位置找到程式；找不到時可以在面板上手動指定。

檔案
  main.js / bridge.js：與 Resolve 溝通、呼叫 YoutubeDownloader
  preload.js / index.html / renderer.js / css：面板畫面
  WorkflowIntegration.node：Blackmagic Design 提供，安裝時從你的 Resolve 複製，不包含在原始碼裡
