using Lumina.Excel.Sheets;

namespace AetherKit.Game;

/// <summary>把遊戲裡的東西換成文字指令（目前只剩情感動作，面板上顯示在名稱底下）。</summary>
public static class GameCommands
{
    /// <summary>
    /// 情感動作沒有通用指令，每個都有自己的 /指令。
    /// 從 Excel 的 TextCommand 拿，所以會自動是這個客戶端的在地化寫法。
    /// </summary>
    public static string Emote(Emote emote)
    {
        var text = emote.TextCommand.ValueNullable;
        if (text is not { } command) return string.Empty;

        foreach (var candidate in new[] { command.Command, command.ShortCommand, command.Alias })
        {
            var value = candidate.ExtractText();
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }

        return string.Empty;
    }
}
