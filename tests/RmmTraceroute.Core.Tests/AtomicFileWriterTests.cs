using System;
using System.IO;
using System.Linq;
using System.Text;
using RmmTraceroute.Core.Reporting;
using Xunit;

namespace RmmTraceroute.Core.Tests
{
    /// <summary>
    /// Spec criterion 14: output files are written atomically, because an RMM agent may terminate
    /// the process mid-write and a truncated document at the expected path is worse than none.
    /// </summary>
    public class AtomicFileWriterTests : IDisposable
    {
        private readonly string _directory;

        public AtomicFileWriterTests()
        {
            _directory = Path.Combine(Path.GetTempPath(), "rmmtr-atomic-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, true);
            }
            catch (IOException)
            {
            }
        }

        [Fact]
        public void TheDocumentLandsCompleteAndWithoutAByteOrderMark()
        {
            string path = Path.Combine(_directory, "trace.json");

            AtomicFileWriter.Write(path, "{\"schemaVersion\":\"1.0\"}");

            Assert.Equal("{\"schemaVersion\":\"1.0\"}", File.ReadAllText(path));

            // A BOM ahead of '{' breaks a surprising number of parsers and log shippers.
            byte[] bytes = File.ReadAllBytes(path);
            Assert.Equal((byte)'{', bytes[0]);
            Assert.Equal(Encoding.UTF8.GetBytes("{\"schemaVersion\":\"1.0\"}"), bytes);
        }

        [Fact]
        public void NoTemporaryFileIsLeftBehind()
        {
            string path = Path.Combine(_directory, "trace.json");

            AtomicFileWriter.Write(path, new string('x', 200000));

            Assert.Equal(new[] { "trace.json" }, Directory.GetFiles(_directory).Select(Path.GetFileName).ToArray());
        }

        /// <summary>
        /// The property criterion 14 actually buys: an existing document is never observed
        /// half-replaced. The target either holds the old document or the new one — a reader that
        /// opens it at any moment gets something complete.
        /// </summary>
        [Fact]
        public void ReplacingAnExistingDocumentIsAllOrNothing()
        {
            string path = Path.Combine(_directory, "trace.json");
            string previous = "{\"schemaVersion\":\"1.0\",\"run\":\"first\"}";
            string next = "{\"schemaVersion\":\"1.0\",\"run\":\"second\"}" + new string(' ', 100000);

            AtomicFileWriter.Write(path, previous);

            // Held open for reading throughout the replace, as a consumer polling the file would.
            using (var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                AtomicFileWriter.Write(path, next);

                // The open handle still sees the whole previous document, not a truncated one.
                reader.Seek(0, SeekOrigin.Begin);
                var buffer = new byte[previous.Length];
                int read = reader.Read(buffer, 0, buffer.Length);
                Assert.Equal(previous, Encoding.UTF8.GetString(buffer, 0, read));
            }

            Assert.Equal(next, File.ReadAllText(path));
        }

        [Fact]
        public void AMissingDirectoryIsCreatedRatherThanFailingACompletedDiagnostic()
        {
            string path = Path.Combine(_directory, "nested", "deeper", "trace.json");

            AtomicFileWriter.Write(path, "{}");

            Assert.Equal("{}", File.ReadAllText(path));
        }
    }
}
