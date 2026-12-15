using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace MecWise.Blazor.Api.Services
{
    /// <summary>
    /// Reads the real destinations of the hyperlinks inside an Office document.
    /// </summary>
    /// <remarks>
    /// This exists because of a gap that is invisible from the outside. In a .docx the words of a
    /// link and the address it actually opens are stored in SEPARATE PARTS of the file: the text
    /// sits in word/document.xml, while the destination sits in word/_rels/document.xml.rels. Every
    /// text-extraction route - including the file_search the vetting runs on - reads the first and
    /// never the second.
    ///
    /// So a document can display "https://login.microsoftonline.com/" over a link that opens
    /// somewhere else entirely, and a reviewer reading the text sees only the reassuring half. It is
    /// not that the model judges the link badly; it is never shown the thing worth judging.
    ///
    /// Verified 27-Aug-2026 on a purpose-built file: the real target appeared nowhere in the
    /// document text.
    ///
    /// Covers the OOXML formats - .docx, .xlsx, .pptx and their macro-enabled variants - which are
    /// all ZIP packages recording external links the same way, plus .pdf by a separate route. No new
    /// dependency for either.
    ///
    /// What each format yields differs, and callers should not paper over it:
    /// - Word gives BOTH halves, so a mismatch between the words and the destination can be pointed
    ///   at directly (see LooksDisguised).
    /// - Excel, PowerPoint and PDF give the destination ALONE. The reviewer sees the visible text by
    ///   its own route and can still notice a contradiction, but nothing here can name it.
    ///
    /// NOT covered: the pre-2007 binary formats .doc, .xls and .ppt, which are OLE compound files
    /// with an entirely different structure - and .doc is the single most common upload in this
    /// system, so that gap is larger than it looks.
    ///
    /// An empty result therefore always means "no links found", NEVER "this document has no links".
    /// </remarks>
    public static class DocumentLinkExtractor
    {
        /// <summary>Relationship type marking a hyperlink, whatever the OOXML flavour.</summary>
        private const string HyperlinkRelType =
            "http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink";

        private static readonly XNamespace PackageRels =
            "http://schemas.openxmlformats.org/package/2006/relationships";
        private static readonly XNamespace WordMain =
            "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        private static readonly XNamespace OfficeRels =
            "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

        // Bounds. The input is an untrusted upload, so every one of these is a refusal to be led
        // somewhere expensive by a small file: a few hundred bytes of ZIP can describe gigabytes of
        // output, and a package can name thousands of parts.
        private const int MaxEntries = 400;
        private const int MaxEntryBytes = 8 * 1024 * 1024;
        private const int MaxLinks = 40;
        private const int MaxDisplayTextChars = 120;

        /// <summary>
        /// One hyperlink: what it appears to say, and where it actually goes.
        /// </summary>
        public class DocumentLink
        {
            /// <summary>The words shown to the reader. Empty when the format hides them from us.</summary>
            public string DisplayText { get; set; } = string.Empty;

            /// <summary>The address the link actually opens.</summary>
            public string Target { get; set; } = string.Empty;

            /// <summary>
            /// True when the visible words look like a web address that is not the one being opened
            /// - the disguise this whole class exists to surface.
            /// </summary>
            public bool LooksDisguised
            {
                get
                {
                    string shown = DisplayText.Trim();
                    if (shown.Length == 0 || Target.Length == 0) return false;

                    // Only meaningful when the text is ITSELF an address. "Click here" pointing at a
                    // real site is ordinary writing; "microsoft.com" pointing elsewhere is not.
                    if (!LooksLikeUrl(shown)) return false;

                    return !string.Equals(HostOf(shown), HostOf(Target), StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        /// <summary>
        /// Every external hyperlink found in the document, or an empty list for a format that is not
        /// read here and for anything unreadable.
        /// </summary>
        /// <remarks>
        /// Never throws. This runs inside a content check whose job is to reach a verdict; a
        /// malformed upload should cost the caller the link information, not the whole review. An
        /// empty list therefore always means "nothing found", NEVER "nothing there".
        /// </remarks>
        public static List<DocumentLink> Extract(byte[] fileBytes, string fileName)
        {
            if (fileBytes == null || fileBytes.Length == 0) return new List<DocumentLink>();
            if (IsOoxmlName(fileName)) return ExtractFromOoxml(fileBytes, fileName);
            if (IsPdfName(fileName)) return ExtractFromPdf(fileBytes, fileName);

            return new List<DocumentLink>();
        }

        /// <summary>
        /// Hyperlinks from an OOXML package, paired with their display text where the format allows.
        /// </summary>
        private static List<DocumentLink> ExtractFromOoxml(byte[] fileBytes, string fileName)
        {
            var links = new List<DocumentLink>();

            try
            {
                using (var stream = new MemoryStream(fileBytes, writable: false))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    // Every part, addressed by a normalised path. The OPC spec says these are
                    // separated with forward slashes, but a package can be built by something that
                    // wrote the platform's separator instead, and a reader that only understands one
                    // of the two silently finds nothing rather than failing. Both are accepted.
                    var entriesByPath = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);

                    int seen = 0;
                    foreach (ZipArchiveEntry packagePart in archive.Entries)
                    {
                        if (++seen > MaxEntries) break;
                        entriesByPath[NormalisePath(packagePart.FullName)] = packagePart;
                    }

                    // id -> target, keyed per relationship part so two parts reusing "rId4" for
                    // different links do not overwrite one another.
                    var targetsByPart = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

                    foreach (var candidate in entriesByPath)
                    {
                        if (!candidate.Key.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)) continue;

                        ZipArchiveEntry entry = candidate.Value;
                        XDocument rels = ReadXml(entry);
                        if (rels == null) continue;

                        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (XElement rel in rels.Descendants(PackageRels + "Relationship"))
                        {
                            string type = (string)rel.Attribute("Type") ?? string.Empty;
                            string mode = (string)rel.Attribute("TargetMode") ?? string.Empty;
                            string id = (string)rel.Attribute("Id") ?? string.Empty;
                            string target = (string)rel.Attribute("Target") ?? string.Empty;

                            // External only. An internal relationship points at another part of the
                            // same file - a bookmark, an image - and cannot take a reader anywhere.
                            if (!string.Equals(type, HyperlinkRelType, StringComparison.OrdinalIgnoreCase)) continue;
                            if (!string.Equals(mode, "External", StringComparison.OrdinalIgnoreCase)) continue;
                            if (id.Length == 0 || target.Length == 0) continue;

                            map[id] = target;
                        }

                        if (map.Count > 0) targetsByPart[OwningPartOf(candidate.Key)] = map;
                    }

                    // Word is read whether or not any hyperlink RELATIONSHIP was found, because it
                    // has a second way of storing a link that involves no relationship at all - see
                    // ReadWordFieldLinks. Returning early on an empty relationship map, which this
                    // used to do, missed those documents entirely.
                    var describedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    foreach (var candidate in entriesByPath)
                    {
                        if (!candidate.Key.EndsWith("word/document.xml", StringComparison.OrdinalIgnoreCase)) continue;

                        XDocument document = ReadXml(candidate.Value);
                        if (document == null) continue;

                        // FORM 1 - <w:hyperlink r:id="rId4">, resolved through the relationship part.
                        Dictionary<string, string> targets;
                        if (targetsByPart.TryGetValue(candidate.Key, out targets))
                        {
                            foreach (XElement hyperlink in document.Descendants(WordMain + "hyperlink"))
                            {
                                string id = (string)hyperlink.Attribute(OfficeRels + "id") ?? string.Empty;
                                if (id.Length == 0 || !targets.ContainsKey(id)) continue;

                                // A link's words are split across however many runs Word felt like
                                // using, so they are stitched back together rather than read from one
                                // node.
                                string shown = string.Concat(hyperlink.Descendants(WordMain + "t").Select(t => t.Value)).Trim();

                                Add(links, Shorten(shown), targets[id]);
                                describedTargets.Add(targets[id]);
                                if (links.Count >= MaxLinks) return links;
                            }
                        }

                        // FORM 2 - the HYPERLINK field code, which carries its own address.
                        foreach (var found in ReadWordFieldLinks(document))
                        {
                            Add(links, Shorten(found.DisplayText), found.Target);
                            describedTargets.Add(found.Target);
                            if (links.Count >= MaxLinks) return links;
                        }
                    }

                    // Everything not paired above: spreadsheets, slides, and any Word link whose
                    // display text could not be located. Reported target-only, because a destination
                    // with no words is still worth the reviewer's attention.
                    foreach (var part in targetsByPart)
                    {
                        foreach (string target in part.Value.Values)
                        {
                            if (describedTargets.Contains(target)) continue;

                            Add(links, string.Empty, target);
                            if (links.Count >= MaxLinks) return links;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // Includes InvalidDataException for anything that is not really a ZIP - a .docx
                // extension on a file that is not one is exactly the sort of upload this check sees.
                Debug.WriteLine($"DocumentLinkExtractor could not read '{fileName}': {ex.Message}");
            }

            return links;
        }

        #region "Word field-code links"
        /// <summary>
        /// Links stored as Word HYPERLINK FIELD CODES rather than as relationships.
        /// </summary>
        /// <remarks>
        /// Word has two entirely separate ways of recording the same link, and a document may use
        /// either. The modern one is a &lt;w:hyperlink r:id="rId4"&gt; element pointing at a
        /// relationship. The other is a field code, which carries the address inline and creates NO
        /// relationship at all:
        ///
        ///   fldChar begin | instrText: HYPERLINK "http://..." | fldChar separate |
        ///   the visible runs | fldChar end
        ///
        /// Documents converted from HTML, produced by report generators, or pasted in from a browser
        /// routinely use this form - and a reader that only knows the relationship form reports such
        /// a file as having no links whatsoever, which is exactly the wrong answer to give about a
        /// document carrying a disguised one. Found the hard way on a real upload, 27-Aug-2026.
        ///
        /// The parts arrive as a flat run of sibling elements rather than as a container, so the
        /// document is walked in order with a small state machine: collect the instruction between
        /// "begin" and "separate", collect the visible text between "separate" and "end".
        /// </remarks>
        private static IEnumerable<DocumentLink> ReadWordFieldLinks(XDocument document)
        {
            var found = new List<DocumentLink>();

            // HYPERLINK "http://..."  — also tolerates an unquoted address, and ignores trailing
            // switches such as \l "bookmark" or \o "tooltip" that may follow it.
            var instruction = new System.Text.RegularExpressions.Regex(
                "HYPERLINK\\s+(?:\"([^\"]+)\"|(\\S+))",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            const int None = 0, InInstruction = 1, InDisplay = 2;

            int state = None;
            var instr = new StringBuilder();
            var shown = new StringBuilder();

            foreach (XElement el in document.Descendants())
            {
                if (el.Name == WordMain + "fldChar")
                {
                    switch (((string)el.Attribute(WordMain + "fldCharType") ?? string.Empty).ToLowerInvariant())
                    {
                        case "begin":
                            state = InInstruction;
                            instr.Clear();
                            shown.Clear();
                            break;

                        case "separate":
                            if (state == InInstruction) state = InDisplay;
                            break;

                        case "end":
                            if (state != None)
                            {
                                var match = instruction.Match(instr.ToString());
                                if (match.Success)
                                {
                                    string target = (match.Groups[1].Success ? match.Groups[1] : match.Groups[2]).Value.Trim();

                                    // Fields cover far more than links - page numbers, dates, merge
                                    // fields - so only an actual address is taken, and an in-document
                                    // "#bookmark" jump is not one.
                                    if (target.Length > 0 && !target.StartsWith("#"))
                                    {
                                        found.Add(new DocumentLink
                                        {
                                            DisplayText = shown.ToString().Trim(),
                                            Target = target
                                        });
                                    }
                                }
                            }
                            state = None;
                            instr.Clear();
                            shown.Clear();
                            break;
                    }

                    continue;
                }

                if (state == InInstruction && el.Name == WordMain + "instrText")
                {
                    instr.Append(el.Value);
                }
                else if (state == InDisplay && el.Name == WordMain + "t")
                {
                    shown.Append(el.Value);
                }

                if (found.Count >= MaxLinks) break;
            }

            return found;
        }
        #endregion

        #region "PDF"
        /// <summary>
        /// Link destinations from a PDF, WITHOUT the words shown over them.
        /// </summary>
        /// <remarks>
        /// A PDF keeps a link in two unrelated places. The destination lives in a link ANNOTATION,
        /// a small dictionary reading roughly
        /// <c>/Subtype /Link /A &lt;&lt; /S /URI /URI (https://example.com) &gt;&gt;</c>, while the
        /// words the reader sees are drawn by the page content stream and are related to the
        /// annotation only by overlapping the same rectangle on the page. Pairing the two therefore
        /// means decompressing the content stream, extracting positioned text, and intersecting it
        /// with the annotation's rectangle — a real PDF engine, and a library this project does not
        /// have.
        ///
        /// So this returns destinations alone, exactly as spreadsheets and slides already do. That is
        /// still worth having: the reviewer reads the document's visible text through its own route,
        /// so giving it the true destinations lets it notice a contradiction, even though nothing can
        /// point at the mismatch as directly as Word's paired form does.
        ///
        /// Measured 27-Aug-2026 against 39 real uploaded PDFs: 8 contained hyperlinks and all 8 had
        /// their destinations readable exactly this way, so the scan is worth doing despite being
        /// unable to see inside compressed object streams.
        ///
        /// The compression caveat is real and unfixable here. A PDF may store its annotations inside
        /// an /ObjStm, where this finds nothing — which is why an empty result is reported as "none
        /// found" and never as "none present".
        /// </remarks>
        private static List<DocumentLink> ExtractFromPdf(byte[] fileBytes, string fileName)
        {
            var links = new List<DocumentLink>();

            try
            {
                // Latin-1 maps every byte to exactly one character and never fails, so the file can
                // be searched as text without the compressed regions throwing or being mangled into
                // replacement characters that would swallow a nearby match.
                string raw = System.Text.Encoding.GetEncoding(28591).GetString(fileBytes);

                // /URI ( ... ) — the literal-string form, which is what every PDF in the sample used.
                // The inner alternation lets a backslash escape any character, so an escaped ")"
                // inside the address does not end the match early.
                var literal = new System.Text.RegularExpressions.Regex(
                    @"/URI\s*\(((?:[^()\\]|\\.)*)\)",
                    System.Text.RegularExpressions.RegexOptions.Compiled);

                foreach (System.Text.RegularExpressions.Match match in literal.Matches(raw))
                {
                    AddIfUrl(links, DecodePdfLiteral(match.Groups[1].Value));
                    if (links.Count >= MaxLinks) return links;
                }

                // /URI <48 74 74 70...> — the hex-string form. Rare, and the reason to bother is that
                // a writer wanting to keep an address out of plain sight would choose exactly this.
                var hex = new System.Text.RegularExpressions.Regex(
                    @"/URI\s*<([0-9A-Fa-f\s]+)>",
                    System.Text.RegularExpressions.RegexOptions.Compiled);

                foreach (System.Text.RegularExpressions.Match match in hex.Matches(raw))
                {
                    AddIfUrl(links, DecodePdfHex(match.Groups[1].Value));
                    if (links.Count >= MaxLinks) return links;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"DocumentLinkExtractor could not scan PDF '{fileName}': {ex.Message}");
            }

            return links;
        }

        /// <summary>
        /// Records a candidate only if it really is an address.
        /// </summary>
        /// <remarks>
        /// The scan runs over the whole file including compressed regions, so "/URI" can occur inside
        /// binary noise and match something meaningless. Requiring a known scheme is what separates a
        /// link from a coincidence. javascript: and file: are deliberately kept rather than filtered
        /// out — a document carrying either is far more interesting to a reviewer than one carrying
        /// an ordinary web address.
        /// </remarks>
        private static void AddIfUrl(List<DocumentLink> links, string candidate)
        {
            string target = (candidate ?? string.Empty).Trim();
            if (target.Length == 0 || target.Length > 2000) return;

            string lower = target.ToLowerInvariant();
            bool known = lower.StartsWith("http://") || lower.StartsWith("https://") ||
                         lower.StartsWith("ftp://") || lower.StartsWith("mailto:") ||
                         lower.StartsWith("file://") || lower.StartsWith("javascript:");

            if (!known) return;

            // Display text is unavailable from a PDF, so every one of these is target-only.
            Add(links, string.Empty, target);
        }

        /// <summary>
        /// Turns a PDF literal string into the text it stands for.
        /// </summary>
        private static string DecodePdfLiteral(string value)
        {
            var sb = new StringBuilder(value.Length);

            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] != '\\') { sb.Append(value[i]); continue; }
                if (++i >= value.Length) break;

                char escaped = value[i];
                switch (escaped)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case '(': sb.Append('('); break;
                    case ')': sb.Append(')'); break;
                    case '\\': sb.Append('\\'); break;
                    default:
                        // \ddd octal, up to three digits.
                        if (escaped >= '0' && escaped <= '7')
                        {
                            int code = 0, digits = 0;
                            while (digits < 3 && i < value.Length && value[i] >= '0' && value[i] <= '7')
                            {
                                code = (code * 8) + (value[i] - '0');
                                i++; digits++;
                            }
                            i--;
                            sb.Append((char)code);
                        }
                        else
                        {
                            // A backslash before anything else is simply dropped, per the spec.
                            sb.Append(escaped);
                        }
                        break;
                }
            }

            return StripUtf16Bom(sb.ToString());
        }

        /// <summary>
        /// Turns a PDF hex string into the text it stands for.
        /// </summary>
        private static string DecodePdfHex(string value)
        {
            var digits = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                if (Uri.IsHexDigit(c)) digits.Append(c);
            }

            // An odd trailing digit is padded with zero, per the spec.
            if (digits.Length % 2 == 1) digits.Append('0');

            var sb = new StringBuilder(digits.Length / 2);
            for (int i = 0; i + 1 < digits.Length; i += 2)
            {
                sb.Append((char)Convert.ToInt32(digits.ToString(i, 2), 16));
            }

            return StripUtf16Bom(sb.ToString());
        }

        /// <summary>
        /// Reads a UTF-16BE string back to ordinary text when the PDF byte-order mark says it is one.
        /// </summary>
        private static string StripUtf16Bom(string text)
        {
            if (text.Length < 2 || text[0] != 'þ' || text[1] != 'ÿ') return text;

            var sb = new StringBuilder((text.Length - 2) / 2);
            for (int i = 2; i + 1 < text.Length; i += 2)
            {
                sb.Append((char)((text[i] << 8) | text[i + 1]));
            }

            return sb.ToString();
        }

        private static bool IsPdfName(string fileName)
        {
            return string.Equals(Path.GetExtension(fileName ?? string.Empty), ".pdf",
                                 StringComparison.OrdinalIgnoreCase);
        }
        #endregion

        #region "Helpers"
        /// <summary>
        /// Adds a link unless the same destination is already recorded with the same wording.
        /// </summary>
        /// <remarks>
        /// A footer link repeated on forty pages is one fact, not forty, and the reviewer's attention
        /// is the thing being spent. The same target under DIFFERENT wording is kept, though - that
        /// difference is evidence.
        /// </remarks>
        private static void Add(List<DocumentLink> links, string displayText, string target)
        {
            bool already = links.Any(l =>
                string.Equals(l.Target, target, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(l.DisplayText, displayText, StringComparison.OrdinalIgnoreCase));

            if (already) return;

            links.Add(new DocumentLink { DisplayText = displayText, Target = target });
        }

        /// <summary>
        /// Bounds a link's display text so one enormous run cannot fill the reviewer's prompt.
        /// </summary>
        private static string Shorten(string displayText)
        {
            string text = (displayText ?? string.Empty).Trim();

            return text.Length > MaxDisplayTextChars
                ? text.Substring(0, MaxDisplayTextChars) + "..."
                : text;
        }

        /// <summary>
        /// A package path in the one form the rest of this class compares against.
        /// </summary>
        private static string NormalisePath(string path)
        {
            return (path ?? string.Empty).Replace('\\', '/').TrimStart('/');
        }

        /// <summary>
        /// The part a .rels file describes: word/_rels/document.xml.rels covers word/document.xml.
        /// </summary>
        private static string OwningPartOf(string relsPath)
        {
            int marker = relsPath.LastIndexOf("_rels/", StringComparison.OrdinalIgnoreCase);
            if (marker < 0) return relsPath;

            string folder = relsPath.Substring(0, marker);
            string name = relsPath.Substring(marker + "_rels/".Length);

            if (name.EndsWith(".rels", StringComparison.OrdinalIgnoreCase))
            {
                name = name.Substring(0, name.Length - ".rels".Length);
            }

            return folder + name;
        }

        /// <summary>
        /// Reads one entry as XML, refusing anything larger than the cap.
        /// </summary>
        private static XDocument ReadXml(ZipArchiveEntry entry)
        {
            if (entry.Length > MaxEntryBytes) return null;

            try
            {
                using (Stream raw = entry.Open())
                using (var limited = new MemoryStream())
                {
                    // The declared length is what the ZIP claims, not what it will produce, so the
                    // copy is bounded again as it runs.
                    var buffer = new byte[81920];
                    int total = 0;
                    int read;

                    while ((read = raw.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        total += read;
                        if (total > MaxEntryBytes) return null;
                        limited.Write(buffer, 0, read);
                    }

                    limited.Position = 0;

                    // DTD processing stays off: this is untrusted XML, and an external entity is a
                    // way to make the server fetch things on the document's behalf.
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
                Debug.WriteLine($"DocumentLinkExtractor could not parse '{entry.FullName}': {ex.Message}");
                return null;
            }
        }

        private static bool IsOoxmlName(string fileName)
        {
            string ext = (Path.GetExtension(fileName ?? string.Empty) ?? string.Empty).ToLowerInvariant();

            return ext == ".docx" || ext == ".docm" ||
                   ext == ".xlsx" || ext == ".xlsm" ||
                   ext == ".pptx" || ext == ".pptm";
        }

        /// <summary>
        /// Whether a piece of display text is itself trying to be a web address.
        /// </summary>
        private static bool LooksLikeUrl(string text)
        {
            string lower = text.ToLowerInvariant();

            if (lower.StartsWith("http://") || lower.StartsWith("https://") || lower.StartsWith("www.")) return true;

            // A bare domain - "microsoft.com/security" - with no spaces in it.
            return !lower.Contains(" ") && lower.Contains(".") && lower.IndexOf('.') > 0;
        }

        /// <summary>
        /// The host part of an address, for comparing what a link says against where it goes.
        /// </summary>
        private static string HostOf(string url)
        {
            string text = (url ?? string.Empty).Trim();
            if (text.Length == 0) return string.Empty;

            int scheme = text.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) text = text.Substring(scheme + 3);

            // Credentials before an @ are a classic disguise of their own
            // ("microsoft.com@attacker.example"), and the host is what follows.
            int at = text.IndexOf('@');
            if (at >= 0) text = text.Substring(at + 1);

            int slash = text.IndexOfAny(new[] { '/', '?', '#' });
            if (slash >= 0) text = text.Substring(0, slash);

            int colon = text.IndexOf(':');
            if (colon >= 0) text = text.Substring(0, colon);

            return text.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? text.Substring(4) : text;
        }
        #endregion
    }
}