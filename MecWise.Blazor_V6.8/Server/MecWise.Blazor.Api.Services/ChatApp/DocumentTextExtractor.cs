using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MecWise.Blazor.DevExpress;

namespace MecWise.Blazor.Api.Services
{
    /// <summary>
    /// Turns an uploaded file into plain text for a model that cannot open the format itself.
    /// </summary>
    /// <remarks>
    /// The Responses API reads PDFs and images natively; everything else has to arrive as text.
    /// This is the one place that knows which formats can be read and how:
    ///
    /// - Word family (.doc .docx .docm .dot .dotx .rtf .odt) and spreadsheets (.xls .xlsx .xlsm)
    ///   go through DevExpress, which handles the pre-2007 binary formats too.
    /// - PowerPoint (.pptx .pptm) is read straight out of the OOXML package - DevExpress has no
    ///   presentation reader, and the slide text is plain XML.
    /// - Text-like files (.txt .csv .md .json .xml .html .sql ...) are decoded as text.
    ///
    /// Anything else is reported as unsupported rather than guessed at. Decoding a .zip or an
    /// .exe "as text" would hand the model garbage and let it pass a verdict on nothing.
    ///
    /// Never throws: an unreadable file comes back with <see cref="Result.Error"/> set.
    /// </remarks>
    public static class DocumentTextExtractor
    {
        public class Result
        {
            public string Text { get; set; } = string.Empty;
            public string Error { get; set; }
            public bool Truncated { get; set; }
            public bool Ok => Error == null;
        }

        private static readonly HashSet<string> WordExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".doc", ".docx", ".docm", ".dot", ".dotx", ".dotm", ".rtf", ".odt" };

        private static readonly HashSet<string> SpreadsheetExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".xls", ".xlsx", ".xlsm", ".xlt", ".xltx", ".xltm" };

        private static readonly HashSet<string> PresentationExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".pptx", ".pptm", ".potx", ".potm" };

        private static readonly HashSet<string> TextExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".txt", ".csv", ".tsv", ".md", ".json", ".xml", ".html", ".htm", ".sql", ".log",
              ".yaml", ".yml", ".ini", ".cfg", ".conf" };

        /// <summary>True when <see cref="Extract"/> knows how to read this file name.</summary>
        public static bool IsSupported(string fileName)
        {
            string ext = ExtensionOf(fileName);
            return WordExtensions.Contains(ext) || SpreadsheetExtensions.Contains(ext) ||
                   PresentationExtensions.Contains(ext) || TextExtensions.Contains(ext) ||
                   ext == ".pdf";
        }

        /// <summary>
        /// The text of the file, bounded to roughly <paramref name="maxChars"/> characters.
        /// </summary>
        public static Result Extract(byte[] bytes, string fileName, int maxChars)
        {
            var result = new Result();

            if (bytes == null || bytes.Length == 0)
            {
                result.Error = "the file is empty";
                return result;
            }

            string ext = ExtensionOf(fileName);

            try
            {
                if (WordExtensions.Contains(ext))
                {
                    result.Text = DocumentTextHelper.WordToText(bytes);
                }
                else if (SpreadsheetExtensions.Contains(ext))
                {
                    result.Text = DocumentTextHelper.SpreadsheetToText(bytes, maxChars);
                }
                else if (PresentationExtensions.Contains(ext))
                {
                    result.Text = PresentationToText(bytes, maxChars);
                }
                else if (ext == ".pdf")
                {
                    result.Text = DocumentTextHelper.PdfToText(bytes, maxChars);
                }
                else if (TextExtensions.Contains(ext))
                {
                    result.Text = DecodeText(bytes);
                }
                else
                {
                    result.Error = $"the file type '{ext}' is not supported for reading";
                    return result;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"DocumentTextExtractor could not read '{fileName}': {ex}");
                result.Error = "the file could not be opened" +
                               (string.IsNullOrWhiteSpace(ex.Message) ? "" : " - " + FirstLine(ex.Message));
                return result;
            }

            result.Text = result.Text ?? string.Empty;
            if (result.Text.Length > maxChars)
            {
                result.Text = result.Text.Substring(0, maxChars);
                result.Truncated = true;
            }

            return result;
        }

        #region "PowerPoint"
        private static readonly XNamespace DrawingMain =
            "http://schemas.openxmlformats.org/drawingml/2006/main";

        private const int MaxPackageEntryBytes = 8 * 1024 * 1024;

        /// <summary>
        /// Slide text in slide order, followed by any speaker notes.
        /// </summary>
        private static string PresentationToText(byte[] bytes, int maxChars)
        {
            var sb = new StringBuilder();
            var slidePattern = new Regex(@"^ppt/slides/slide(\d+)\.xml$", RegexOptions.IgnoreCase);
            var notesPattern = new Regex(@"^ppt/notesSlides/notesSlide(\d+)\.xml$", RegexOptions.IgnoreCase);

            using (var stream = new MemoryStream(bytes, writable: false))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                var slides = new List<KeyValuePair<int, ZipArchiveEntry>>();
                var notes = new List<KeyValuePair<int, ZipArchiveEntry>>();

                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string path = entry.FullName.Replace('\\', '/').TrimStart('/');

                    Match m = slidePattern.Match(path);
                    if (m.Success) { slides.Add(new KeyValuePair<int, ZipArchiveEntry>(int.Parse(m.Groups[1].Value), entry)); continue; }

                    m = notesPattern.Match(path);
                    if (m.Success) notes.Add(new KeyValuePair<int, ZipArchiveEntry>(int.Parse(m.Groups[1].Value), entry));
                }

                foreach (var slide in slides.OrderBy(s => s.Key))
                {
                    sb.AppendLine($"--- Slide {slide.Key} ---");
                    AppendParagraphs(sb, ReadXml(slide.Value));
                    if (sb.Length >= maxChars) return sb.ToString();
                }

                foreach (var note in notes.OrderBy(n => n.Key))
                {
                    XDocument doc = ReadXml(note.Value);
                    if (doc == null) continue;

                    var before = sb.Length;
                    sb.AppendLine($"--- Notes for slide {note.Key} ---");
                    AppendParagraphs(sb, doc);
                    if (sb.Length >= maxChars) return sb.ToString();
                }
            }

            return sb.ToString();
        }

        private static void AppendParagraphs(StringBuilder sb, XDocument doc)
        {
            if (doc == null) return;

            foreach (XElement paragraph in doc.Descendants(DrawingMain + "p"))
            {
                string line = string.Concat(paragraph.Descendants(DrawingMain + "t").Select(t => t.Value)).Trim();
                if (line.Length > 0) sb.AppendLine(line);
            }
        }

        /// <summary>
        /// One package part as XML, with the usual precautions for untrusted input.
        /// </summary>
        private static XDocument ReadXml(ZipArchiveEntry entry)
        {
            if (entry.Length > MaxPackageEntryBytes) return null;

            try
            {
                using (Stream raw = entry.Open())
                using (var limited = new MemoryStream())
                {
                    var buffer = new byte[81920];
                    int total = 0, read;
                    while ((read = raw.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        total += read;
                        if (total > MaxPackageEntryBytes) return null;
                        limited.Write(buffer, 0, read);
                    }
                    limited.Position = 0;

                    var settings = new System.Xml.XmlReaderSettings
                    {
                        DtdProcessing = System.Xml.DtdProcessing.Prohibit,
                        XmlResolver = null
                    };
                    using (var reader = System.Xml.XmlReader.Create(limited, settings))
                    {
                        return XDocument.Load(reader);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"DocumentTextExtractor could not parse '{entry.FullName}': {ex.Message}");
                return null;
            }
        }
        #endregion

        #region "Helpers"
        /// <summary>
        /// Bytes as text, honouring a byte-order mark and defaulting to UTF-8.
        /// </summary>
        private static string DecodeText(byte[] bytes)
        {
            using (var stream = new MemoryStream(bytes, writable: false))
            using (var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                return reader.ReadToEnd();
            }
        }

        private static string ExtensionOf(string fileName)
        {
            return (Path.GetExtension(fileName ?? string.Empty) ?? string.Empty).ToLowerInvariant();
        }

        private static string FirstLine(string text)
        {
            int cut = text.IndexOfAny(new[] { '\r', '\n' });
            return cut < 0 ? text : text.Substring(0, cut);
        }
        #endregion
    }
}
