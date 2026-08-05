using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace RmmTraceroute.Core.Reporting
{
    /// <summary>
    /// Writes a file so that the target path only ever holds a complete document.
    ///
    /// Spec criterion 14, and it is not theoretical: Datto RMM forcibly terminates components.
    /// A process killed halfway through a 40 KB JSON document leaves a truncated file that parses
    /// as invalid — or worse, parses as valid and is short. The consumer has no way to tell that
    /// from a genuine result, so the write is staged and swapped instead.
    /// </summary>
    public static class AtomicFileWriter
    {
        /// <summary>
        /// Writes <paramref name="content"/> to <paramref name="path"/> via a temporary file in the
        /// same directory, flushed to disk before the swap. Same-directory matters: a rename across
        /// volumes is a copy, and a copy is not atomic.
        /// </summary>
        public static void Write(string path, string content)
        {
            if (string.IsNullOrEmpty(path))
            {
                throw new ArgumentNullException("path");
            }

            string full = Path.GetFullPath(path);
            string directory = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string temporary = Path.Combine(
                directory ?? ".",
                string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}.{1}.tmp",
                    Path.GetFileName(full),
                    Guid.NewGuid().ToString("N")));

            try
            {
                // UTF-8 without a BOM: the document is consumed by parsers and log shippers, and a
                // BOM ahead of '{' breaks a surprising number of them.
                var encoding = new UTF8Encoding(false);
                using (var stream = new FileStream(
                    temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, encoding))
                {
                    writer.Write(content);
                    writer.Flush();

                    // Force the bytes to disk before the swap. Without this the rename can be
                    // durable while the content it points at is not.
                    stream.Flush(true);
                }

                Swap(temporary, full);
            }
            finally
            {
                TryDelete(temporary);
            }
        }

        /// <summary>
        /// Replaces the target with the staged file. <see cref="File.Move(string, string)"/> fails
        /// when the target exists on Windows, so an existing file is replaced in place — which is
        /// also the atomic path, rather than delete-then-move leaving a window with no file at all.
        /// </summary>
        private static void Swap(string temporary, string target)
        {
            if (!File.Exists(target))
            {
                File.Move(temporary, target);
                return;
            }

            // No backup file is kept: the previous document has no value once a newer run exists,
            // and a stray .bak beside the output is its own kind of confusing.
            File.Replace(temporary, target, null, true);
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
                // The staged file has already been swapped or is held briefly by a scanner.
                // Leaving it behind is not worth failing a completed diagnostic over.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
