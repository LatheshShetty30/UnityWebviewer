namespace VrWebView
{
    /// <summary>
    /// Optional. <see cref="WebKey"/> has no letters, so a backend must also implement this for page
    /// shortcuts such as Ctrl+A/C/X/Z to work. Without it only Ctrl+V (paste as text) works on pages.
    /// </summary>
    public interface IWebCharacterKeys
    {
        void PressCharacter(char character, WebModifiers modifiers);
    }
}
