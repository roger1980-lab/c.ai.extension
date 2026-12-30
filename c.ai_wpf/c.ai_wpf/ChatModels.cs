using System.Collections.Generic;
using System.Windows;

namespace c.ai_wpf
{
    /// <summary>對話窗中的一則訊息。</summary>
    public class ChatMessage
    {
        public bool IsMe { get; set; }
        public bool IsError { get; set; }
        public string Sender { get; set; }
        public string Text { get; set; }
        public List<ChatChoice> Choices { get; set; } = new List<ChatChoice>();

        public string SenderLine => "🤖 " + Sender + ":";
        public Visibility ChoicesVisibility => Choices.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility TextVisibility => string.IsNullOrEmpty(Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>可點選的選項：顯示文字與實際送出的文字。</summary>
    public class ChatChoice
    {
        public string Label { get; set; }
        public string Value { get; set; }

        public ChatChoice(string label, string value = null)
        {
            Label = label;
            Value = value ?? label;
        }
    }
}
