using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.Inspect
{
    /// <summary>
    /// One field of an inspection result, as the admin defined it on the INSPECT row.
    /// Kind is one of: text, number, boolean, choice, position.
    /// </summary>
    public class InspectField
    {
        public string Name { get; set; }
        public string Kind { get; set; } = "text";
        public string Description { get; set; }
        public List<string> Choices { get; set; } = new List<string>();

        public bool IsPosition => Kind == "position";
    }

    /// <summary>
    /// The photo an inspection runs on: the bytes as uploaded plus the name the user knows it by.
    /// </summary>
    public class InspectImageSource
    {
        public string Name { get; set; }
        public byte[] Bytes { get; set; }
        /// <summary>
        /// True when these bytes are the filed copy, which FileService downsized to 1024px on
        /// upload, rather than the photo as the user sent it. The vision model shrinks the photo
        /// anyway so it does not care; the trained detector does, badly - it needs full resolution
        /// to tile. The YOLO path says so in its answer rather than reporting a thin result as if
        /// the photo had been read properly.
        /// </summary>
        public bool WasDownsized { get; set; }
    }

    /// <summary>
    /// An inspection task = one INSPECT detail row on the agent. Built from four plain columns
    /// (INSPECT_LOOK_FOR, INSPECT_FIELDS, INSPECT_SHOW, INSPECT_ALSO) plus the row's SRC_NAME.
    /// </summary>
    /// <remarks>
    /// INSPECT_FIELDS is deliberately forgiving, because three different admins will write it three
    /// different ways. All of these are accepted and mean the same thing:
    ///
    ///   1. A JSON shape by example (what the approved mockup shows):
    ///        { "findings": [ { "label": "string", "severity": "low | medium | high",
    ///                          "box": [x1, y1, x2, y2], "note": "string" } ] }
    ///   2. A real JSON Schema (an object with "properties") - used as the finding schema as-is.
    ///   3. Plain lines, one per field:
    ///        Severity: low, medium or high
    ///        Where on the image
    ///
    /// Whatever the form, the result the model must return is the same strict shape:
    ///   { "summary": "...", "findings": [ { ...the fields..., "confidence": 0-1 } ] }
    /// </remarks>
    public class InspectTask
    {
        public string Name { get; set; }
        public string LookFor { get; set; }
        public List<InspectField> Fields { get; set; } = new List<InspectField>();
        /// <summary>
        /// What appears under the reply, as ticked by the admin on the "Show result as" multi-pick:
        /// any of image, table, json, file. The order on screen is fixed (image, table, json, file);
        /// the admin chooses WHAT, never the order. Empty = image only.
        /// </summary>
        public List<string> Presenters { get; set; } = new List<string> { "image" };
        /// <summary>When the admin supplied a real JSON Schema for one finding, it is kept verbatim here.</summary>
        public JObject RawFindingSchema { get; set; }

        public const string ConfidenceField = "confidence";

        /// <summary>Name of the field that carries a box, or null when the task has none.</summary>
        public string PositionFieldName
        {
            get
            {
                var f = Fields.FirstOrDefault(x => x.IsPosition);
                if (f != null) return f.Name;
                if (RawFindingSchema != null)
                {
                    var props = RawFindingSchema["properties"] as JObject;
                    if (props != null)
                    {
                        foreach (var p in props.Properties())
                        {
                            if (LooksLikePositionSchema(p.Value as JObject, p.Name)) return p.Name;
                        }
                    }
                }
                return null;
            }
        }

        public bool HasPosition => PositionFieldName != null;

        /// <summary>The field names in display order (excluding confidence, which is always last).</summary>
        public List<string> FieldNames
        {
            get
            {
                if (RawFindingSchema != null)
                {
                    var props = RawFindingSchema["properties"] as JObject;
                    return props == null ? new List<string>() : props.Properties().Select(p => p.Name).Where(n => n != ConfidenceField).ToList();
                }
                return Fields.Select(f => f.Name).Where(n => n != ConfidenceField).ToList();
            }
        }

        // ---- construction ----

        public static InspectTask FromDetailRow(JToken row)
        {
            if (row == null) return null;
            string lookFor = (row["INSPECT_LOOK_FOR"]?.ToString() ?? "").Trim();
            string fieldsText = (row["INSPECT_FIELDS"]?.ToString() ?? "").Trim();
            if (string.IsNullOrWhiteSpace(lookFor) && string.IsNullOrWhiteSpace(fieldsText)) return null;

            var task = new InspectTask
            {
                Name = FirstNonBlank(row["SRC_NAME"]?.ToString(), row["SRC_DESC"]?.ToString(), "Inspection"),
                LookFor = string.IsNullOrWhiteSpace(lookFor) ? "Inspect the image and report what you find." : lookFor
            };

            // Output section, settled 7-Sep-2026: ONE multi-pick ("Show result as", stored in the
            // INSPECT_ALSO column, pipe- or comma-joined) says what appears under the reply. The
            // INSPECT_SHOW column is deliberately not read - it is reserved for the marking style
            // (boxes / circles / ...) once that is built; today every picture is drawn with boxes.
            string picksRaw = row["INSPECT_ALSO"]?.ToString() ?? "";
            var picks = new List<string>();
            foreach (string part in picksRaw.Split(new[] { ',', ';', '|', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string p = NormalizePresenter(part.Trim().ToLowerInvariant());
                if (p != null && !picks.Contains(p)) picks.Add(p);
            }
            // Nothing ticked = the picture alone. An admin who wants findings without a picture
            // ticks table and/or json and leaves image unticked.
            if (picks.Count == 0) picks.Add("image");
            task.Presenters = picks;

            InspectFieldsParser.Parse(fieldsText, task);
            return task;
        }

        private static string NormalizePresenter(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            if (s.Contains("image") || s.Contains("box") || s.Contains("picture") || s.Contains("photo")) return "image";
            if (s.Contains("table") || s.Contains("grid") || s.Contains("list")) return "table";
            if (s.Contains("json") || s.Contains("raw")) return "json";
            if (s.Contains("excel") || s.Contains("file") || s.Contains("pdf") || s.Contains("word")) return "file";
            return null;
        }

        private static string FirstNonBlank(params string[] values)
        {
            foreach (string v in values) if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
            return "";
        }

        // ---- schema ----

        /// <summary>
        /// The strict JSON schema sent to the model. Every property is required and nothing extra is
        /// allowed - that is what makes the answer shape a guarantee rather than a request.
        /// </summary>
        public JObject BuildStrictSchema()
        {
            JObject finding;
            if (RawFindingSchema != null)
            {
                finding = (JObject)RawFindingSchema.DeepClone();
                MakeStrict(finding);
                var props = finding["properties"] as JObject;
                if (props != null && props[ConfidenceField] == null)
                {
                    props[ConfidenceField] = new JObject { ["type"] = "number", ["description"] = "How sure you are, 0 to 1" };
                    var req = finding["required"] as JArray ?? new JArray();
                    req.Add(ConfidenceField);
                    finding["required"] = req;
                }
            }
            else
            {
                var props = new JObject();
                var required = new JArray();
                foreach (var f in Fields)
                {
                    props[f.Name] = PropertyFor(f);
                    required.Add(f.Name);
                }
                if (props[ConfidenceField] == null)
                {
                    props[ConfidenceField] = new JObject { ["type"] = "number", ["description"] = "How sure you are, 0 to 1" };
                    required.Add(ConfidenceField);
                }
                finding = new JObject
                {
                    ["type"] = "object",
                    ["additionalProperties"] = false,
                    ["required"] = required,
                    ["properties"] = props
                };
            }

            return new JObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JArray("summary", "findings"),
                ["properties"] = new JObject
                {
                    ["summary"] = new JObject { ["type"] = "string", ["description"] = "One or two plain sentences on what the image shows and what matters most. If there are no findings, say so here." },
                    ["findings"] = new JObject { ["type"] = "array", ["items"] = finding }
                }
            };
        }

        private static JObject PropertyFor(InspectField f)
        {
            switch (f.Kind)
            {
                case "number":
                    return new JObject { ["type"] = "number", ["description"] = f.Description ?? "" };
                case "boolean":
                    return new JObject { ["type"] = "boolean", ["description"] = f.Description ?? "" };
                case "choice":
                    return new JObject { ["type"] = "string", ["enum"] = new JArray(f.Choices.ToArray()), ["description"] = f.Description ?? "" };
                case "position":
                    return new JObject
                    {
                        ["type"] = "array",
                        ["items"] = new JObject { ["type"] = "number" },
                        ["minItems"] = 4,
                        ["maxItems"] = 4,
                        ["description"] = "x1,y1,x2,y2 of a tight box around the finding, on a 0-1000 scale of the image width and height, origin top-left. " + (f.Description ?? "")
                    };
                default:
                    return new JObject { ["type"] = "string", ["description"] = f.Description ?? "" };
            }
        }

        // Strict mode needs additionalProperties=false and every property required, all the way down.
        private static void MakeStrict(JObject schema)
        {
            if (schema == null) return;
            string type = schema["type"]?.ToString();
            var props = schema["properties"] as JObject;
            if (props != null)
            {
                if (type == null) schema["type"] = "object";
                schema["additionalProperties"] = false;
                schema["required"] = new JArray(props.Properties().Select(p => p.Name).ToArray());
                foreach (var p in props.Properties())
                {
                    var child = p.Value as JObject;
                    if (child == null) continue;
                    if (child["type"] == null && child["enum"] == null && child["properties"] == null && child["items"] == null)
                    {
                        child["type"] = "string";
                    }
                    MakeStrict(child);
                }
            }
            var items = schema["items"] as JObject;
            if (items != null) MakeStrict(items);
        }

        internal static bool LooksLikePositionSchema(JObject prop, string name)
        {
            if (prop == null) return false;
            string n = (name ?? "").ToLowerInvariant();
            if (prop["type"]?.ToString() == "array")
            {
                var items = prop["items"] as JObject;
                string it = items?["type"]?.ToString();
                if (it == "number" || it == "integer") return true;
            }
            return n == "box" || n == "bbox" || n == "position" || n == "bounding_box" || n == "boundingbox";
        }
    }

    /// <summary>
    /// Turns whatever the admin typed into the INSPECT_FIELDS box into fields (or a raw schema).
    /// Never throws: an unreadable box degrades to a sensible default set of fields.
    /// </summary>
    public static class InspectFieldsParser
    {
        public static void Parse(string text, InspectTask task)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0)
            {
                task.Fields = DefaultFields();
                return;
            }

            if (text.StartsWith("{") || text.StartsWith("["))
            {
                JToken token = TryParseJson(text);
                if (token != null)
                {
                    if (TryTakeRawSchema(token, task)) return;
                    var fromExample = FieldsFromExample(token);
                    if (fromExample.Count > 0)
                    {
                        task.Fields = fromExample;
                        return;
                    }
                }
            }

            var fromLines = FieldsFromLines(text);
            task.Fields = fromLines.Count > 0 ? fromLines : DefaultFields();
        }

        public static List<InspectField> DefaultFields()
        {
            return new List<InspectField>
            {
                new InspectField { Name = "label", Kind = "text", Description = "What was found, in a few words" },
                new InspectField { Name = "box", Kind = "position", Description = "Where it is on the image" },
                new InspectField { Name = "note", Kind = "text", Description = "One sentence of detail" }
            };
        }

        // The mockup's shape-by-example is not valid JSON ([x1, y1, x2, y2], bare "number", "0.0 to 1.0").
        // Repair those before parsing, so the admin can paste the example exactly as shown.
        private static JToken TryParseJson(string text)
        {
            try { return JToken.Parse(text); } catch { }
            try
            {
                string fixedText = Regex.Replace(text, @"\[\s*x1\s*,\s*y1\s*,\s*x2\s*,\s*y2\s*\]", "\"position\"", RegexOptions.IgnoreCase);
                // bare words / ranges after a colon -> quoted strings
                fixedText = Regex.Replace(fixedText, @":\s*([A-Za-z0-9][^,\}\]\r\n""]*?)\s*(?=[,\}\]\r\n])", m =>
                {
                    string v = m.Groups[1].Value.Trim();
                    if (v == "true" || v == "false" || v == "null") return ": " + v;
                    if (Regex.IsMatch(v, @"^-?\d+(\.\d+)?$")) return ": " + v;
                    return ": \"" + v.Replace("\"", "'") + "\"";
                });
                // trailing commas
                fixedText = Regex.Replace(fixedText, @",\s*([\}\]])", "$1");
                return JToken.Parse(fixedText);
            }
            catch { return null; }
        }

        private static bool TryTakeRawSchema(JToken token, InspectTask task)
        {
            var obj = token as JObject;
            if (obj == null) return false;
            var props = obj["properties"] as JObject;
            if (props == null) return false;

            // A schema for the whole result ({properties:{findings:{items:{properties}}}}) or for one finding.
            var findings = props["findings"] as JObject;
            var items = findings?["items"] as JObject;
            if (items != null && items["properties"] is JObject)
            {
                task.RawFindingSchema = items;
                return true;
            }
            task.RawFindingSchema = obj;
            return true;
        }

        private static List<InspectField> FieldsFromExample(JToken token)
        {
            JObject example = null;
            if (token is JArray arr)
            {
                example = arr.FirstOrDefault() as JObject;
            }
            else if (token is JObject obj)
            {
                // {"findings":[{...}]} (any wrapper name) -> the object inside the first array
                JObject inner = null;
                foreach (var p in obj.Properties())
                {
                    var a = p.Value as JArray;
                    if (a != null && a.FirstOrDefault() is JObject first) { inner = first; break; }
                }
                example = inner ?? obj;
            }
            var fields = new List<InspectField>();
            if (example == null) return fields;

            foreach (var p in example.Properties())
            {
                string name = Identifier(p.Name);
                if (name.Length == 0 || fields.Any(f => f.Name == name)) continue;
                fields.Add(FieldFromExampleValue(name, p.Value));
            }
            return fields;
        }

        private static InspectField FieldFromExampleValue(string name, JToken value)
        {
            var f = new InspectField { Name = name };
            switch (value.Type)
            {
                case JTokenType.Integer:
                case JTokenType.Float:
                    f.Kind = "number";
                    return f;
                case JTokenType.Boolean:
                    f.Kind = "boolean";
                    return f;
                case JTokenType.Array:
                    {
                        var a = (JArray)value;
                        bool fourNumbersOrCoords = a.Count == 4 && a.All(t => t.Type == JTokenType.Integer || t.Type == JTokenType.Float
                                                                         || Regex.IsMatch(t.ToString(), @"^[xy][12]$", RegexOptions.IgnoreCase));
                        if (fourNumbersOrCoords) { f.Kind = "position"; return f; }
                        f.Kind = "text";
                        f.Description = "Comma-separated list";
                        return f;
                    }
                case JTokenType.String:
                    return ClassifyText(name, value.ToString(), f);
                default:
                    f.Kind = "text";
                    return f;
            }
        }

        private static InspectField ClassifyText(string name, string s, InspectField f)
        {
            string v = (s ?? "").Trim();
            string lower = v.ToLowerInvariant();
            string lname = name.ToLowerInvariant();

            if (lower == "position" || lower == "box" || lower == "bbox" || lower == "bounding box" ||
                lname == "box" || lname == "bbox" || lname == "position" || lname == "bounding_box")
            {
                f.Kind = "position";
                return f;
            }
            if (lower == "string" || lower == "text" || lower == "str")
            {
                f.Kind = "text";
                return f;
            }
            if (lower == "number" || lower == "num" || lower == "int" || lower == "integer" || lower == "float" || lower == "decimal" ||
                Regex.IsMatch(lower, @"^\d+(\.\d+)?\s*(to|-)\s*\d+(\.\d+)?$"))
            {
                f.Kind = "number";
                f.Description = Regex.IsMatch(lower, @"\d") ? "Range " + v : null;
                return f;
            }
            if (lower == "boolean" || lower == "bool" || lower == "yes/no" || lower == "yes or no" || lower == "true/false" || lower == "true or false")
            {
                f.Kind = "boolean";
                return f;
            }
            if (v.Contains("|"))
            {
                f.Kind = "choice";
                f.Choices = v.Split('|').Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
                if (f.Choices.Count >= 2) return f;
            }
            f.Kind = "text";
            f.Description = v;
            return f;
        }

        // Plain lines: "Severity: low, medium or high" / "Where on the image" / "How sure you are, 0 to 1"
        private static List<InspectField> FieldsFromLines(string text)
        {
            var fields = new List<InspectField>();
            var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(l => l.Trim().TrimStart('-', '*').Trim())
                            .Where(l => l.Length > 0);
            int n = 0;
            foreach (string line in lines)
            {
                n++;
                string namePart = line, descPart = "";
                var m = Regex.Match(line, @"^([^:\-]{1,40}?)\s*[:\-]\s*(.+)$");
                if (m.Success) { namePart = m.Groups[1].Value.Trim(); descPart = m.Groups[2].Value.Trim(); }

                string all = (namePart + " " + descPart).ToLowerInvariant();
                var f = new InspectField { Description = descPart.Length > 0 ? descPart : line };

                if (Regex.IsMatch(all, @"\b(where|position|location|box|bounding)\b") || all.Contains("on the image") || all.Contains("on the picture") || all.Contains("on the photo"))
                {
                    f.Kind = "position";
                    f.Name = m.Success ? Identifier(namePart) : "box";
                    if (f.Name.Length == 0 || f.Name == "where" || f.Name == "where_on_the_image") f.Name = "box";
                }
                else if (Regex.IsMatch(all, @"\b(yes or no|yes/no|true or false|whether)\b"))
                {
                    f.Kind = "boolean";
                    f.Name = m.Success ? Identifier(namePart) : "flag_" + n;
                }
                else if (Regex.IsMatch(all, @"\b(number|count|how many|score|percent|amount|size|0 to 1|\d+\s*to\s*\d+)\b") || all.Contains("%"))
                {
                    f.Kind = "number";
                    f.Name = m.Success ? Identifier(namePart) : Identifier(FirstWords(line, 3));
                }
                else
                {
                    var choices = ChoicesFrom(descPart.Length > 0 ? descPart : line);
                    if (choices != null)
                    {
                        f.Kind = "choice";
                        f.Choices = choices;
                    }
                    else
                    {
                        f.Kind = "text";
                    }
                    f.Name = m.Success ? Identifier(namePart) : Identifier(FirstWords(line, 3));
                }
                if (string.IsNullOrEmpty(f.Name)) f.Name = "field_" + n;
                if (fields.Any(x => x.Name == f.Name)) f.Name = f.Name + "_" + n;
                fields.Add(f);
            }
            return fields;
        }

        // "low, medium or high" / "red | green | blue" / "ok/damaged" -> a choice list.
        // A description that merely contains commas ("what was found, in a few words") is NOT a list:
        // a real list has an explicit "or", "|" or "/" separator and short options (1-3 words each).
        private static List<string> ChoicesFrom(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            if (!Regex.IsMatch(s, @"\bor\b|/|\|")) return null;
            var parts = Regex.Split(s, @"\s*(?:,|\bor\b|/|\|)\s*")
                             .Select(p => p.Trim().Trim('.', ';').ToLowerInvariant())
                             .Where(p => p.Length > 0 && p.Length <= 30)
                             .Distinct()
                             .ToList();
            if (parts.Count < 2 || parts.Count > 10) return null;
            if (parts.Any(p => p.Split(' ').Length > 3)) return null;  // phrases, not options
            return parts;
        }

        private static string FirstWords(string s, int count)
        {
            return string.Join(" ", s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Take(count));
        }

        private static string Identifier(string s)
        {
            string id = Regex.Replace((s ?? "").Trim().ToLowerInvariant(), @"[^a-z0-9]+", "_").Trim('_');
            if (id.Length > 40) id = id.Substring(0, 40).TrimEnd('_');
            return id;
        }
    }
}
