namespace ScrcpySeamless.Infrastructure;

internal static class UserDataFile
{
    internal static FileStream CreateNew(string path, FileOptions options = FileOptions.None)
    {
        FileStreamOptions settings = new()
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = options,
        };

        if (OperatingSystem.IsLinux())
        {
            // Set permissions before writing any private bytes, including in shared /tmp.
            settings.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return new FileStream(path, settings);
    }
}
