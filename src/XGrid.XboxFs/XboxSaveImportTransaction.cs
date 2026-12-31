using System.Collections.Generic;
using System.IO;

namespace XGrid.XboxFs;

/// <summary>
/// Destination transaction shared by the image and folder-backed hard-disk
/// save importers. Directory and file names use the FATX path form with
/// backslash separators; the implementation maps them to its storage.
/// </summary>
internal interface IXboxSaveImportTransaction
{
    public List<string> Warnings { get; }

    public int FilesImported { get; set; }

    public int SignaturesResigned { get; set; }

    public int ContentMetaResigned { get; set; }

    public int UnsignedFiles { get; set; }

    public int ReencryptedFiles { get; set; }

    public string EnsureDirectory(string parentPath, string desiredName);

    public void WriteBytes(string directoryPath, string name, byte[] data);

    public void WriteStream(string directoryPath, string name, Stream source, long size);

    public void RewriteBytes(string directoryPath, string name, byte[] data);

    public void ResignContentMetaTree(
        XboxHmacKey destinationHdKey,
        string titlePath,
        int maxDepth,
        int maxBytes,
        bool markInstalled);
}
