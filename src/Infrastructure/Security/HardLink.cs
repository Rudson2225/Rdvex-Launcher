using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace RedeNerd.Infrastructure.Security;

/// <summary>
/// Creates hard links, so copying an instance into a backup does not duplicate its bytes.
///
/// Two calls rather than one: <c>CreateHardLinkW</c> on Windows and POSIX <c>link</c>
/// everywhere else, with the same result — a second name for the same inode. A backup
/// that copied the bytes would let the live instance change underneath the backup, which
/// is the one thing a backup must not do.
///
/// Every failure to *call* the platform returns false rather than throwing. Whether hard
/// links are available is a property of the host — an unprivileged container, a
/// filesystem that does not support them, a stripped runtime — and callers treat "no hard
/// link" as "copy the file instead".
/// </summary>
internal static class HardLink
{
    /// <summary>
    /// Points <paramref name="linkPath"/> at the same file as <paramref name="existingFile"/>.
    /// </summary>
    /// <param name="linkPath">The path to create.</param>
    /// <param name="existingFile">The file the new path should share storage with.</param>
    /// <returns>True when the link was created.</returns>
    public static bool TryCreate(string linkPath, string existingFile)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return CreateHardLinkW(linkPath, existingFile, IntPtr.Zero) != 0;
            }

            return Link(existingFile, linkPath) == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException
            or EntryPointNotFoundException
            or MarshalDirectiveException
            or PlatformNotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// POSIX <c>link(existingPath, newPath)</c>. Argument order is the reverse of this
    /// method's, because the C function names the target second.
    /// </summary>
    [DllImport("libc", EntryPoint = "link", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern int Link(string existingPath, string newPath);

    /// <summary>
    /// Windows <c>CreateHardLinkW</c>. Security attributes are always null: a link that
    /// inherits an ACL is a link whose permissions nobody chose.
    /// </summary>
    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int CreateHardLinkW(string fileName, string existingFileName, nint securityAttributes);
}