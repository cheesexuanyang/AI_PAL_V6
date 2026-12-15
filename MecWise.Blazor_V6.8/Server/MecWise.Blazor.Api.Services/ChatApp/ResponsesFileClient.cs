using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services
{
    /// <summary>
    /// Asks an Azure OpenAI model a question about a set of files, over the Responses API.
    /// </summary>
    /// <remarks>
    /// Replacement for <c>MecWise.Blazor.AzureAssistant.FileSearchClient</c>, written 1-Sep-2026
    /// after the Azure OpenAI Assistants API it ran on was retired (26-Aug-2026; every call now
    /// returns HTTP 410 <c>assistants_api_deprecated</c>). Same shape on purpose - Upload / Ask /
    /// CleanUp / LastError - so the two callers (upload vetting and the chat's file questions)
    /// swap it in without changing their own flow.
    ///
    /// What is different underneath, and better:
    /// - Nothing is stored at Azure. The old route uploaded every file into a vector store, ran
    ///   a thread, polled for it, then deleted everything. This is one HTTP call; CleanUp is
    ///   local bookkeeping.
    /// - The model reads WHOLE documents, not retrieved chunks. file_search only ever showed it
    ///   the passages that matched the question, so a problem on page 30 of a clean-looking
    ///   handbook was simply never seen.
    /// - PDFs and images go to the model as themselves, so a scanned page or a photo can be
    ///   read at all. Word, Excel and PowerPoint are turned into text first - see
    ///   <see cref="DocumentTextExtractor"/> - because the API does not open those formats.
    ///
    /// Limits, all enforced here rather than discovered as an Azure error:
    /// - A request may carry at most 100 PDF pages and ~32 MB of PDF. PDFs that would breach
    ///   that are sent as extracted text instead; a scanned one with no text layer is refused.
    /// - Extracted text is capped per file and per request so a 20 MB spreadsheet cannot
    ///   produce a request the model rejects. Truncation is stated to the model in the part.
    /// </remarks>
    public class ResponsesFileClient
    {
        // The persona the chat's file questions run under. Callers that need something else
        // (vetting, which must answer as JSON) pass their own instructions.
        public const string DEFAULT_INSTRUCTIONS =
            "You are a file question answerer expert. Always return responses formatted in valid HTML and as " +
            "detailed as possible. Use appropriate HTML tags like <p>, <ul>, <ol>, <li>, <b>, and <table> to " +
            "structure the content clearly. Ensure that all responses are strictly based on the content of the " +
            "uploaded documents. When citing the source, include specific details such as the file name and the " +
            "section title or page number from the original document, if available. Avoid vague references and " +
            "ensure citations are as precise and helpful as possible. Do not enclose the HTML response with code " +
            "block markers like ```html; return only the raw HTML content.";

        private const string ApiVersion = "2025-04-01-preview";

        // Responses API limits on inline PDFs, per request.
        private const int MaxNativePdfPages = 100;
        private const long MaxNativePdfBytes = 30L * 1024 * 1024;   // API limit is 32 MB; leave headroom for the rest of the body

        // Text budgets. Per file so one huge spreadsheet does not crowd out the rest; per request
        // so twenty ordinary files still fit the model's context with room to answer.
        private const int MaxTextCharsPerFile = 150_000;
        private const int MaxTextCharsTotal = 400_000;

        // Page images for a file with no text layer. A rendered page costs far more than the same
        // page as text, so these are deliberately tight: enough to read a short image-only
        // document, not enough for a 200-page scan to build a request the model rejects.
        private const int MaxRenderedPagesPerFile = 10;
        private const int MaxRenderedPagesTotal = 20;

        private static readonly HashSet<string> WordExtensionsForRender = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".doc", ".docx", ".docm", ".dot", ".dotx", ".dotm", ".rtf", ".odt" };

        private static readonly HashSet<string> ExcelExtensionsForRender = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".xls", ".xlsx", ".xlsm", ".xlt", ".xltx", ".xltm" };

        // Reasoning models spend output tokens thinking before they answer, so this has to cover
        // both. Too small and the answer is cut off - or never written at all.
        private const int MaxOutputTokens = 8000;

        private const int MaxAttempts = 3;

        private static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };

        private readonly string _endPoint;
        private readonly string _apiKey;
        private readonly string _instructions;
        private readonly string _tag;

        private readonly List<JObject> _parts = new List<JObject>();
        private readonly List<string> _attached = new List<string>();
        private int _nativePdfPages;
        private long _nativePdfBytes;
        private int _textChars;
        private int _renderedPages;

        /// <summary>Why the most recent <see cref="Upload"/> returned false.</summary>
        public string LastError { get; private set; }

        public ResponsesFileClient(string endPoint, string apiKey)
            : this(endPoint, apiKey, null, null)
        {
        }

        public ResponsesFileClient(string endPoint, string apiKey, string instructions, string clientName)
        {
            _endPoint = (endPoint ?? string.Empty).TrimEnd('/');
            _apiKey = apiKey;
            _instructions = string.IsNullOrWhiteSpace(instructions) ? DEFAULT_INSTRUCTIONS : instructions;
            _tag = string.IsNullOrWhiteSpace(clientName) ? "ResponsesFileClient" : clientName;
        }

        /// <summary>
        /// Prepares one file to be included in the next <see cref="Ask"/>. Returns false, with
        /// <see cref="LastError"/> set, for a file the model will not be able to read.
        /// </summary>
        public Task<bool> Upload(string base64Data, string fileName)
        {
            LastError = null;
            string name = string.IsNullOrWhiteSpace(fileName) ? "file" : fileName;

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(base64Data ?? string.Empty);
            }
            catch (FormatException)
            {
                LastError = "the file data is not valid base64";
                return Task.FromResult(false);
            }

            if (bytes.Length == 0)
            {
                LastError = "the file is empty";
                return Task.FromResult(false);
            }

            string ext = (Path.GetExtension(name) ?? string.Empty).ToLowerInvariant();
            string imageMime = ImageMimeType(ext);

            if (imageMime != null)
            {
                _parts.Add(new JObject
                {
                    ["type"] = "input_image",
                    ["image_url"] = $"data:{imageMime};base64,{base64Data}"
                });
                _attached.Add(name);
                return Task.FromResult(true);
            }

            if (ext == ".pdf")
            {
                return Task.FromResult(AddPdf(bytes, base64Data, name));
            }

            DocumentTextExtractor.Result extracted = DocumentTextExtractor.Extract(bytes, name, MaxTextCharsPerFile);
            if (!extracted.Ok)
            {
                LastError = extracted.Error;
                return Task.FromResult(false);
            }
            if (string.IsNullOrWhiteSpace(extracted.Text))
            {
                // No text does not mean nothing to read: a Word or Excel file whose content is
                // pictures extracts to an empty string, because the extractors are text-only.
                // Render its pages and let the model look at them, the way a PDF scan is handled.
                if (AddPageImages(bytes, ext, name))
                {
                    _attached.Add(name);
                    return Task.FromResult(true);
                }

                LastError = "no readable text was found in the file";
                return Task.FromResult(false);
            }

            AddTextPart(name, extracted.Text, extracted.Truncated);
            _attached.Add(name);
            return Task.FromResult(true);
        }

        /// <summary>
        /// Renders an image-only Word or Excel file to page images and attaches them, so the
        /// model can read content the text extractors cannot see. False if this file type has no
        /// renderer, nothing rendered, or the request has no room left for pages.
        /// </summary>
        private bool AddPageImages(byte[] bytes, string ext, string name)
        {
            MecWise.Blazor.DevExpress.ImageHelper.SourceFileType sourceType;
            if (WordExtensionsForRender.Contains(ext))
            {
                sourceType = MecWise.Blazor.DevExpress.ImageHelper.SourceFileType.Word;
            }
            else if (ExcelExtensionsForRender.Contains(ext))
            {
                sourceType = MecWise.Blazor.DevExpress.ImageHelper.SourceFileType.Excel;
            }
            else
            {
                return false;
            }

            List<byte[]> pages;
            try
            {
                pages = new MecWise.Blazor.DevExpress.ImageHelper().ConvertToImage(bytes, sourceType);
            }
            catch (Exception ex)
            {
                // ConvertToImage swallows its own failures, but the renderer needs GDI+ and a temp
                // folder; if that is what went wrong, say so rather than blaming the file.
                Debug.WriteLine($"{_tag}: could not render '{name}' to page images: {ex.Message}");
                return false;
            }

            if (pages == null || pages.Count == 0)
            {
                return false;
            }

            int room = MaxRenderedPagesTotal - _renderedPages;
            if (room <= 0)
            {
                return false;
            }

            int totalPages = pages.Count;
            int taking = Math.Min(Math.Min(totalPages, MaxRenderedPagesPerFile), room);

            // The model is told what it is looking at, and where the pages stop: an answer drawn
            // from page 4 of a 30-page document should not be read as covering the whole file.
            var header = new StringBuilder();
            header.Append("[File: ").Append(name).Append("] has no text to extract - ")
                  .Append(taking == totalPages ? "all " + totalPages : "the first " + taking + " of " + totalPages)
                  .Append(totalPages == 1 ? " page follows" : " pages follow").Append(" as images.");
            if (taking < totalPages)
            {
                header.Append(" NOTE: the remaining pages were not read. Tell the user this if it matters to their question.");
            }
            _parts.Add(new JObject { ["type"] = "input_text", ["text"] = header.ToString() });

            for (int i = 0; i < taking; i++)
            {
                _parts.Add(new JObject
                {
                    ["type"] = "input_image",
                    ["image_url"] = $"data:image/jpeg;base64,{Convert.ToBase64String(pages[i])}"
                });
            }
            _renderedPages += taking;

            Debug.WriteLine($"{_tag}: '{name}' had no text; attached {taking} of {totalPages} page image(s)");
            return true;
        }

        /// <summary>
        /// A PDF goes to the model as a PDF while the request has room for it, and as text once
        /// it does not. Sending the file itself is what lets scans and images inside it be read.
        /// </summary>
        private bool AddPdf(byte[] bytes, string base64Data, string name)
        {
            int pages = -1;
            try
            {
                pages = MecWise.Blazor.DevExpress.DocumentTextHelper.PdfPageCount(bytes);
            }
            catch (Exception ex)
            {
                // Unknown page count is not a refusal: let the API be the judge of the file.
                Debug.WriteLine($"{_tag}: could not count pages of '{name}': {ex.Message}");
            }

            bool fitsPages = pages < 0 || _nativePdfPages + pages <= MaxNativePdfPages;
            bool fitsBytes = _nativePdfBytes + bytes.Length <= MaxNativePdfBytes;

            if (fitsPages && fitsBytes)
            {
                _parts.Add(new JObject
                {
                    ["type"] = "input_file",
                    ["filename"] = name,
                    ["file_data"] = $"data:application/pdf;base64,{base64Data}"
                });
                _nativePdfPages += Math.Max(pages, 0);
                _nativePdfBytes += bytes.Length;
                _attached.Add(name);
                return true;
            }

            DocumentTextExtractor.Result extracted = DocumentTextExtractor.Extract(bytes, name, MaxTextCharsPerFile);
            if (!extracted.Ok)
            {
                LastError = extracted.Error;
                return false;
            }
            if (string.IsNullOrWhiteSpace(extracted.Text))
            {
                LastError = $"the PDF is {(pages > 0 ? pages + " pages" : "too large")} - over the limit for reading it directly - " +
                            "and has no text layer to read instead (a scanned document?)";
                return false;
            }

            AddTextPart(name, extracted.Text, extracted.Truncated);
            _attached.Add(name);
            return true;
        }

        /// <summary>
        /// Adds a file's text as one clearly delimited block, within the request's total budget.
        /// </summary>
        /// <remarks>
        /// The delimiters matter for the vetting use: the block is untrusted material, and a
        /// reader that can see exactly where the document starts and stops is harder to talk to
        /// from inside it.
        /// </remarks>
        private void AddTextPart(string name, string text, bool truncatedPerFile)
        {
            bool truncated = truncatedPerFile;

            int remaining = MaxTextCharsTotal - _textChars;
            if (text.Length > remaining)
            {
                text = remaining > 0 ? text.Substring(0, remaining) : string.Empty;
                truncated = true;
            }
            _textChars += text.Length;

            var sb = new StringBuilder();
            sb.Append("[File: ").Append(name).Append(']');
            if (truncated)
            {
                sb.Append(" (NOTE: this file's text was cut short at the size limit; the remainder was not read)");
            }
            sb.AppendLine();
            sb.AppendLine("<<<BEGIN FILE CONTENT>>>");
            sb.AppendLine(text);
            sb.Append("<<<END FILE CONTENT>>>");

            _parts.Add(new JObject
            {
                ["type"] = "input_text",
                ["text"] = sb.ToString()
            });
        }

        /// <summary>
        /// Sends the prepared files and the question to the model and returns its answer text.
        /// Throws on an HTTP failure so the caller can report what Azure said.
        /// </summary>
        public async Task<string> Ask(string deploymentName, string question)
        {
            var content = new JArray();
            foreach (JObject part in _parts) content.Add(part);
            content.Add(new JObject { ["type"] = "input_text", ["text"] = question ?? string.Empty });

            var body = new JObject
            {
                ["model"] = deploymentName,
                ["instructions"] = _instructions,
                ["input"] = new JArray
                {
                    new JObject { ["role"] = "user", ["content"] = content }
                },
                ["max_output_tokens"] = MaxOutputTokens
            };

            string url = $"{_endPoint}/openai/responses?api-version={ApiVersion}";
            string payload = body.ToString(Formatting.None);

            Debug.WriteLine($"{_tag}: POST {url} | model={deploymentName} | files={_attached.Count} | payload={payload.Length} chars");

            string lastError = null;
            for (int attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                HttpResponseMessage response;
                string responseBody;
                try
                {
                    using (var request = new HttpRequestMessage(HttpMethod.Post, url))
                    {
                        request.Headers.Add("api-key", _apiKey);
                        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                        response = await _http.SendAsync(request);
                    }
                    responseBody = await response.Content.ReadAsStringAsync();
                }
                catch (Exception ex) when (attempt < MaxAttempts)
                {
                    // Network-level failure: worth one more go.
                    lastError = ex.Message;
                    Debug.WriteLine($"{_tag}: attempt {attempt} failed: {ex.Message}");
                    await Task.Delay(2000 * attempt);
                    continue;
                }

                int status = (int)response.StatusCode;

                // The Responses API is known to return the odd transient 5xx on PDF input, and a
                // 429 is by definition temporary. Anything else is a real answer.
                if ((status >= 500 || status == 429) && attempt < MaxAttempts)
                {
                    lastError = $"HTTP {status}";
                    Debug.WriteLine($"{_tag}: attempt {attempt} got HTTP {status}: {Trim(responseBody, 300)}");
                    await Task.Delay(2000 * attempt);
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new HttpRequestException($"HTTP {status} from the Responses API: {DescribeError(responseBody)}");
                }

                return ExtractAnswer(responseBody);
            }

            throw new HttpRequestException("The Responses API did not answer: " + (lastError ?? "unknown error"));
        }

        /// <summary>
        /// Forgets the prepared files. Nothing was stored at Azure, so there is nothing to
        /// delete there - kept for the callers' finally blocks, which always call it.
        /// </summary>
        public Task<bool> CleanUp()
        {
            _parts.Clear();
            _attached.Clear();
            _nativePdfPages = 0;
            _nativePdfBytes = 0;
            _textChars = 0;
            _renderedPages = 0;
            return Task.FromResult(true);
        }

        #region "Response parsing"
        /// <summary>
        /// The assistant's text out of a Responses API reply. The output array may lead with a
        /// "reasoning" item; the words live in the last "message" item.
        /// </summary>
        private string ExtractAnswer(string responseBody)
        {
            JObject obj = JObject.Parse(responseBody);

            var output = obj["output"] as JArray;
            if (output != null)
            {
                for (int i = output.Count - 1; i >= 0; i--)
                {
                    if ((string)output[i]["type"] != "message") continue;

                    var content = output[i]["content"] as JArray;
                    if (content == null) continue;

                    JToken textBlock = content.FirstOrDefault(c => (string)c["type"] == "output_text")
                                       ?? content.FirstOrDefault(c => c["text"] != null);
                    if (textBlock != null)
                    {
                        return (string)textBlock["text"] ?? string.Empty;
                    }
                }
            }

            // No message. Say why if the API did.
            string status = (string)obj["status"];
            string reason = (string)obj["incomplete_details"]?["reason"];
            string errorMessage = (string)obj["error"]?["message"];

            if (!string.IsNullOrEmpty(errorMessage))
                throw new InvalidOperationException("The model returned an error: " + errorMessage);
            if (status == "incomplete")
                throw new InvalidOperationException("The model's answer was incomplete" +
                                                    (string.IsNullOrEmpty(reason) ? "." : $" ({reason})."));

            Debug.WriteLine($"{_tag}: no message in response. Keys: {string.Join(",", obj.Properties().Select(p => p.Name))}");
            return string.Empty;
        }

        /// <summary>
        /// A short, readable version of an Azure error body - the code and message, not the JSON.
        /// </summary>
        private static string DescribeError(string responseBody)
        {
            try
            {
                JObject obj = JObject.Parse(responseBody);
                JToken error = obj["error"] ?? obj;
                string code = (string)error["code"];
                string message = (string)error["message"];
                if (!string.IsNullOrEmpty(message))
                {
                    return string.IsNullOrEmpty(code) ? message : $"{code}: {message}";
                }
            }
            catch
            {
                // not JSON; fall through to the raw text
            }
            return Trim(responseBody, 300);
        }

        private static string Trim(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return "(empty)";
            text = text.Replace("\r", " ").Replace("\n", " ");
            return text.Length <= max ? text : text.Substring(0, max) + "...";
        }
        #endregion

        private static string ImageMimeType(string ext)
        {
            switch (ext)
            {
                case ".png": return "image/png";
                case ".jpg":
                case ".jpeg": return "image/jpeg";
                case ".gif": return "image/gif";
                case ".webp": return "image/webp";
                default: return null;
            }
        }
    }
}
