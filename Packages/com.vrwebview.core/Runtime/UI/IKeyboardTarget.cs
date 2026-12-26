namespace VrWebView
{
    /// <summary>Receives input from <see cref="VirtualKeyboard"/> and the physical keyboard.</summary>
    public interface IKeyboardTarget
    {
        void TypeText(string text);
        void PressKey(WebKey key, WebModifiers modifiers);
        /// <summary>A character key pressed together with Ctrl, Alt or Meta (e.g. 'c' + Ctrl).</summary>
        void Shortcut(char character, WebModifiers modifiers);
    }
}
