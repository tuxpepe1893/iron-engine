namespace GodotTools
{
    public enum ExternalEditorId : long
    {
        // The values are stored in the editor settings, keep them stable.
        // 2 (Visual Studio for Mac) and 3 (MonoDevelop) were removed.
        None = 0,
        VisualStudio = 1, // TODO (Windows-only)
        VsCode = 4,
        Rider = 5,
        CustomEditor = 6,
        Fleet = 7,
    }
}
