YoutubeDownloader 繁體中文版 — DaVinci Resolve Studio 面板
============================================================

在 DaVinci Resolve Studio 裡貼上連結，下載影片或只有音軌，預覽、設入點／出點，
再放到播放頭、接在結尾，或直接拖到時間軸上的任何位置。

安裝（兩種擇一，裝好後重新啟動 DaVinci Resolve）
  A. 單獨安裝：執行 YoutubeDownloader-TW-v<版本>-DaVinciResolve-panel.msi
     （需要系統管理員權限；面板自帶一份 YoutubeDownloader，不必另外安裝程式）
  B. 已經有 YoutubeDownloader：按「設定 → 擴充功能與外掛 → DaVinci Resolve 面板 → 安裝」
  之後從「工作區 → Workflow Integrations → YoutubeDownloader」開啟。
  （Workflow Integrations 只有 Studio 版有，免費版不能用。）

使用
  1. 貼上 YouTube 或其他網站的連結，選「影片」或「只要音軌」，按「下載」
     下載的檔案先放在「暫存」，還沒進專案、也還沒進任何素材資料夾
  2. 點一下預覽。要只用一段：播放到起點按 I（入點）、到終點按 O（出點），Alt+X 清除
     ← / → 逐格移動（Shift：一秒）
  3. 放進專案（這時才把檔案存進素材資料夾、匯入媒體池的「YouTube」資料夾）：
     ‧ 放到播放頭：放在時間軸播放頭的位置、選的軌道上；那裡已有素材就自動改放到上方的空軌
     ‧ 接在結尾：接在時間軸最後面
     ‧ 只加入媒體池：不放進時間軸
     ‧ 拖曳：把左邊任一列或「拖到時間軸」拖到 Resolve 時間軸上的任何位置
       有設入點／出點時，會先剪出那一段（幾秒鐘），拖進去的就是那一段
     「影像＋聲音／只要聲音」決定放影像加聲音，還是只放聲音
  4. 關閉面板時，還在暫存、沒加入專案的素材會刪除（會先問你）

檔案存在哪裡
  媒體池裡超過一半的素材在同一個資料夾時：那個資料夾裡的「YouTube」資料夾
  沒有這種多數時：「下載\YouTube\<專案名稱>」
  也可以在面板下方「變更位置…」自己指定（每個專案分開記）。

格式
  影片：H.264 + AAC 的 MP4；音軌：AAC 的 M4A。Resolve 直接就能讀，不需轉檔。

需要
  YoutubeDownloader 2.2.0 以上（面板透過它下載與剪片段，會用到程式裡登入的 Google 帳號）。
  面板依序找：面板上指定的程式、已安裝的 YoutubeDownloader、面板自帶的 bin\YoutubeDownloader.exe。

檔案
  main.js / bridge.js：與 Resolve 溝通、暫存與素材資料夾、呼叫 YoutubeDownloader
  preload.js / index.html / renderer.js / css / img：面板畫面
  WorkflowIntegration.node：Blackmagic Design 提供，安裝時從你的 Resolve 複製，不包含在原始碼裡
