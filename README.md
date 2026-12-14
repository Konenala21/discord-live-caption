# DC 即時字幕

讓**官方 Discord 桌面版**的語音有即時繁中字幕。

做法：只擷取 Discord 的聲音，傳到本機網頁，用音量 0 的播放器播出來，讓 **Chrome 內建的即時字幕和即時翻譯**處理。不修改 Discord，不需要 API 金鑰，不用安裝語音模型。

## 需求

- Windows 10 2004 以上，64 位元（目前只在 Windows 10 22H2 實測過）
- Google Chrome
- Discord 桌面版

## 安裝

1. 到 [Releases](https://github.com/Konenala21/discord-live-caption/releases/latest) 下載 zip，**整包解壓縮**。`DCSubtitle.exe` 要和 `caption.html` 放在同一個資料夾。
2. 執行檔沒有程式簽章，Windows 跳出警告時按「其他資訊」→「仍要執行」。不放心的話可以下載原始碼，雙擊 `build.bat` 自己編譯（用 Windows 內建的 C# 編譯器，不用下載其他工具）。
3. 在 Chrome 開啟 `chrome://settings/accessibility`，打開「即時字幕」和「即時翻譯」。第一次 Chrome 會下載語音模型。

## 使用

1. 執行 `DCSubtitle.exe`，右下角系統匣會出現圖示。
2. 在開出的網頁按「開始字幕」。
3. Discord 有人講話，字幕就會出現。

系統匣右鍵選單：

| 選項 | 作用 |
|---|---|
| 開啟字幕頁 | 重新開啟網頁 |
| 背景模式（獨立小視窗） | 改用小視窗，不佔瀏覽器分頁 |
| 字幕出現後藏起視窗 | 背景模式下，聽到人聲後把小視窗移到畫面外 |
| 結束 | 關閉程式 |

Discord PTB 或 Canary 版要帶程式名稱，例如 `DCSubtitle.exe DiscordCanary.exe`。

## 限制

- 分不出是誰在講話。
- 字幕語言和翻譯目標由 Chrome 的設定決定。
- 網頁介面和選單只有繁體中文。
- 程式只監聽 `localhost:8787`，並且只接受自己網頁的連線。

## 隱私

語音辨識在你的電腦上進行。開啟翻譯時，**辨識出的字幕文字會傳給 Google**。語音頻道裡有其他人，使用前請告知他們。

## 授權

[MIT](LICENSE)
