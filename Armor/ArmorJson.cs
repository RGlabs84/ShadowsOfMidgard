using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ShadowsOfMidgard
{
    // =====================================================================================
    // WHY SoM HAND-ROLLS THE ARMOUR FILE INSTEAD OF USING UnityEngine.JsonUtility
    // =====================================================================================
    //
    // THE EVIDENCE. The first external test session (2026-08-13, Valheim + ~60 mods, Gale
    // profile) logged this, and the log is unambiguous:
    //
    //     [SoM] Wrote armour data v3: 663 item(s) -> '...\config\SoM_ArmorData.json'.
    //
    // The file that call produced, timestamped to the same minute, was TWENTY-FOUR BYTES:
    //
    //     {
    //         "DataVersion": 3
    //     }
    //
    // Not truncated - a truncated write of the real document would begin
    // `{\n    "DataVersion": 3,\n    "Armors": [` and there is no comma after the 3. It is a
    // complete, well-formed serialisation of an ArmorDataFile in which the `Armors` field was
    // simply not emitted. `JsonUtility.ToJson` returned that string while `file.Armors`
    // referenced a live 663-element List.
    //
    // WHAT WAS CHECKED AND RULED OUT. The shipped DLL's metadata was read back with
    // ReflectionOnlyLoad: `ArmorDataFile` and `ArmorRecord` both carry the Serializable type
    // flag, `Armors` is a public instance field of type List<ArmorRecord>, and every
    // ArmorRecord member is a public field of a primitive type. `Save()` is the only writer in
    // the mod and `AllArmorData` is never null on any path. There is no IL post-processing in
    // the build. By every rule JsonUtility documents, that field should have been written.
    //
    // SO THE MECHANISM IS STILL UNEXPLAINED, and that is precisely the argument for not using
    // it here. A serializer that can drop an entire collection with no exception, no warning
    // and no way to detect it from the returned string is the wrong tool for a file whose
    // whole purpose is to be durable and hand-editable. The failure is silent in both
    // directions, too: a serializer that will not WRITE the field will not READ it either, so
    // the next launch loads zero records from a perfectly good file, re-derives everything,
    // and writes the same empty stub back. Every "Protected": true the user ever set is lost
    // on the next launch and nothing anywhere says so.
    //
    // WHAT THIS COSTS AND WHAT IT BUYS. About 200 lines that will never change, because the
    // shape will never change: a version int and a flat array of eight scalar fields. In
    // exchange the store gains three things JsonUtility could not give it -
    //
    //   * The bytes are ours. What Save() composes is what lands on disk.
    //   * A hand edit that breaks the file reports WHERE. JsonUtility answers a malformed
    //     document with a bare ArgumentException naming nothing; this reports the character
    //     offset and the character it did not expect, which is the difference between "your
    //     armour file is broken" and "line 412 has a trailing comma".
    //   * Unknown keys survive being read but are dropped on write, which is the same
    //     contract JsonUtility had, stated out loud rather than discovered.
    //
    // SCOPE. This is NOT a general JSON library and must not grow into one. It reads exactly
    // the two shapes SoM has ever written - the versioned wrapper, and the pre-versioning bare
    // array - and it writes exactly one. Nested objects and arrays are skipped rather than
    // represented, because no field in the record shape is either.
    // =====================================================================================

    /// <summary>
    /// Reader and writer for SoM_ArmorData.json. See the file header for why this exists rather
    /// than a <c>JsonUtility</c> call.
    /// </summary>
    internal static class ArmorJson
    {
        /// <summary>
        /// Thrown for a document this reader cannot make sense of. The message names the offset,
        /// which is the whole point of the class - <see cref="ArmorDataStore.Load"/> puts it in
        /// front of the user.
        /// </summary>
        internal sealed class ParseException : Exception
        {
            internal ParseException(string message) : base(message) { }
        }

        // =====================================================================
        // WRITE
        // =====================================================================

        /// <summary>
        /// Serialises the wrapper. Pretty-printed with four spaces, matching what JsonUtility
        /// produced, so an existing file does not show up as one enormous diff after an upgrade.
        ///
        /// A null record, or one with no <c>PrefabName</c>, is SKIPPED rather than written as a
        /// hole: the prefab name is the record's identity and an entry without one can never be
        /// looked up, re-derived or hand-fixed. The count returned is the number actually
        /// written, so <see cref="ArmorDataStore.Save"/> can verify against it rather than
        /// against the list length it hoped for.
        /// </summary>
        internal static string Write(int dataVersion, List<ArmorRecord> records, out int written)
        {
            written = 0;

            // Roughly 150 bytes an entry. One allocation up front beats twenty doublings on a
            // thousand-item catalogue, and this runs on a load path where a spike is visible.
            var sb = new StringBuilder(256 + (records?.Count ?? 0) * 150);

            sb.Append("{\n    \"DataVersion\": ")
              .Append(dataVersion.ToString(CultureInfo.InvariantCulture))
              .Append(",\n    \"Armors\": [");

            if (records != null)
            {
                for (int i = 0; i < records.Count; i++)
                {
                    ArmorRecord r = records[i];
                    if (r == null || string.IsNullOrEmpty(r.PrefabName)) continue;

                    if (written > 0) sb.Append(',');
                    written++;

                    sb.Append("\n        {\n");
                    Field(sb, "PrefabName", r.PrefabName); sb.Append(",\n");
                    Field(sb, "ItemName", r.ItemName); sb.Append(",\n");

                    sb.Append("            \"BaseArmor\": ").Append(Number(r.BaseArmor)).Append(",\n");

                    Field(sb, "Weight", r.Weight); sb.Append(",\n");
                    Field(sb, "Material", r.Material); sb.Append(",\n");

                    sb.Append("            \"Camo\": ").Append(r.Camo ? "true" : "false").Append(",\n");

                    Field(sb, "CamoKeyword", r.CamoKeyword); sb.Append(",\n");

                    sb.Append("            \"Protected\": ").Append(r.Protected ? "true" : "false")
                      .Append("\n        }");
                }
            }

            // "[]" rather than "[\n    ]" for an empty catalogue - an empty array on one line is
            // recognisable at a glance as "nothing was catalogued", which is a state worth being
            // able to spot in a bug report.
            if (written > 0) sb.Append("\n    ");
            sb.Append("]\n}\n");

            return sb.ToString();
        }

        private static void Field(StringBuilder sb, string key, string value)
        {
            sb.Append("            \"").Append(key).Append("\": ");
            AppendString(sb, value);
        }

        /// <summary>
        /// Invariant culture, always. A German or Swedish locale formats 12.5 as "12,5", which
        /// would produce a file that this reader rejects and that no JSON parser anywhere would
        /// accept - and it would only happen on those users' machines, which is the worst
        /// possible shape for a bug.
        ///
        /// "R" round-trips exactly. NaN and the infinities are not valid JSON numbers in any
        /// dialect, so they are written as 0 rather than as a token that would poison the file;
        /// a NaN armour rating is meaningless anyway and the classifier re-derives it.
        /// </summary>
        private static string Number(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return "0";
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        private static void AppendString(StringBuilder sb, string value)
        {
            if (value == null) { sb.Append("\"\""); return; }

            sb.Append('"');

            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        // Control characters must be escaped; everything else, including the
                        // whole of non-ASCII, is written literally. Prefab names and
                        // localisation tokens are ASCII in practice, but a modded item name is
                        // whatever its author typed and the file is written as UTF-8.
                        if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }

            sb.Append('"');
        }

        // =====================================================================
        // READ
        // =====================================================================

        /// <summary>
        /// Parses either on-disk shape and returns the file's data version, filling
        /// <paramref name="records"/> either way.
        ///
        /// Returns 1 for a bare top-level array and for a wrapper with no (or a non-positive)
        /// DataVersion - both mean "written before versioning existed", which is what makes the
        /// migration fire. An empty or whitespace-only file is reported as
        /// <paramref name="currentVersion"/>, because a file with nothing in it is not a stale
        /// file and must not produce a migration warning about data that does not exist.
        /// </summary>
        internal static int Read(string json, int currentVersion, out List<ArmorRecord> records)
        {
            records = new List<ArmorRecord>();

            if (string.IsNullOrEmpty(json)) return currentVersion;

            int i = 0;
            SkipWhitespace(json, ref i);
            if (i >= json.Length) return currentVersion;

            if (json[i] == '[')
            {
                ReadRecordArray(json, ref i, records);
                SkipWhitespace(json, ref i);
                ExpectEnd(json, i);
                return 1;
            }

            if (json[i] != '{')
                throw new ParseException(
                    $"the file starts with '{json[i]}' at offset {i}; a JSON document must start with " +
                    "'{' or '['");

            int version = 0;
            bool sawArmors = false;

            i++;   // past '{'
            SkipWhitespace(json, ref i);

            if (Peek(json, i) == '}') { i++; }
            else
            {
                while (true)
                {
                    SkipWhitespace(json, ref i);
                    string key = ReadString(json, ref i);

                    SkipWhitespace(json, ref i);
                    Expect(json, ref i, ':');
                    SkipWhitespace(json, ref i);

                    if (string.Equals(key, "DataVersion", StringComparison.Ordinal))
                    {
                        version = (int)ReadNumber(json, ref i);
                    }
                    else if (string.Equals(key, "Armors", StringComparison.Ordinal))
                    {
                        sawArmors = true;

                        // A literal null here is how a serializer that has lost the field writes
                        // it. Treated as an empty catalogue rather than an error, because the
                        // classifier will refill it - but see ArmorDataStore.Save, which is the
                        // half that notices.
                        if (Peek(json, i) == 'n') { ReadLiteral(json, ref i, "null"); }
                        else ReadRecordArray(json, ref i, records);
                    }
                    else
                    {
                        // Forward compatibility: a key written by a newer build is skipped, not
                        // rejected. It is NOT preserved through a save - stated on the class.
                        SkipValue(json, ref i);
                    }

                    SkipWhitespace(json, ref i);
                    char c = Peek(json, i);

                    if (c == ',') { i++; continue; }
                    if (c == '}') { i++; break; }

                    throw new ParseException(
                        $"expected ',' or '}}' after the value for \"{key}\" at offset {i}, found " +
                        Describe(c));
                }
            }

            SkipWhitespace(json, ref i);
            ExpectEnd(json, i);

            // A WRAPPER WITH NO "Armors" KEY AT ALL IS THE JsonUtility FAILURE, ON THE WAY BACK
            // IN. It is not a parse error - the document is valid - so it is reported by the
            // store rather than thrown here. Version 0/absent still means "pre-versioning".
            if (!sawArmors && version >= currentVersion)
                ShadowsOfMidgard.Log?.LogWarning(
                    "[SoM] The armour data file carries a version stamp but no \"Armors\" key at all, " +
                    "so it describes no items. Every item will be re-classified this launch and the " +
                    "file rewritten. If it also contained hand edits, they are in the .bak beside it.");

            return version <= 0 ? 1 : version;
        }

        private static void ReadRecordArray(string s, ref int i, List<ArmorRecord> into)
        {
            Expect(s, ref i, '[');
            SkipWhitespace(s, ref i);

            if (Peek(s, i) == ']') { i++; return; }

            while (true)
            {
                SkipWhitespace(s, ref i);
                into.Add(ReadRecord(s, ref i));
                SkipWhitespace(s, ref i);

                char c = Peek(s, i);
                if (c == ',') { i++; continue; }
                if (c == ']') { i++; return; }

                throw new ParseException(
                    $"expected ',' or ']' between armour entries at offset {i}, found {Describe(c)} " +
                    "(a trailing comma after the last entry is the usual cause)");
            }
        }

        private static ArmorRecord ReadRecord(string s, ref int i)
        {
            var rec = new ArmorRecord();

            Expect(s, ref i, '{');
            SkipWhitespace(s, ref i);

            if (Peek(s, i) == '}') { i++; return rec; }

            while (true)
            {
                SkipWhitespace(s, ref i);
                string key = ReadString(s, ref i);

                SkipWhitespace(s, ref i);
                Expect(s, ref i, ':');
                SkipWhitespace(s, ref i);

                switch (key)
                {
                    case "PrefabName": rec.PrefabName = ReadStringOrNull(s, ref i); break;
                    case "ItemName": rec.ItemName = ReadStringOrNull(s, ref i); break;
                    case "BaseArmor": rec.BaseArmor = ReadNumber(s, ref i); break;
                    case "Weight": rec.Weight = ReadStringOrNull(s, ref i); break;
                    case "Material": rec.Material = ReadStringOrNull(s, ref i); break;
                    case "Camo": rec.Camo = ReadBool(s, ref i); break;
                    case "CamoKeyword": rec.CamoKeyword = ReadStringOrNull(s, ref i); break;
                    case "Protected": rec.Protected = ReadBool(s, ref i); break;
                    default: SkipValue(s, ref i); break;
                }

                SkipWhitespace(s, ref i);
                char c = Peek(s, i);

                if (c == ',') { i++; continue; }
                if (c == '}') { i++; return rec; }

                throw new ParseException(
                    $"expected ',' or '}}' after \"{key}\" at offset {i}, found {Describe(c)}");
            }
        }

        // ---- scalars ---------------------------------------------------------------------

        private static void SkipWhitespace(string s, ref int i)
        {
            while (i < s.Length)
            {
                char c = s[i];
                if (c == ' ' || c == '\t' || c == '\n' || c == '\r') { i++; continue; }
                break;
            }
        }

        private static char Peek(string s, int i) => i < s.Length ? s[i] : '\0';

        private static void Expect(string s, ref int i, char expected)
        {
            if (i >= s.Length || s[i] != expected)
                throw new ParseException($"expected '{expected}' at offset {i}, found {Describe(Peek(s, i))}");

            i++;
        }

        private static void ExpectEnd(string s, int i)
        {
            if (i < s.Length)
                throw new ParseException(
                    $"unexpected {Describe(s[i])} at offset {i}, after the end of the document");
        }

        private static string Describe(char c)
        {
            if (c == '\0') return "the end of the file";
            if (c < ' ') return $"control character 0x{((int)c):x2}";
            return $"'{c}'";
        }

        private static string ReadStringOrNull(string s, ref int i)
        {
            if (Peek(s, i) == 'n') { ReadLiteral(s, ref i, "null"); return null; }
            return ReadString(s, ref i);
        }

        private static string ReadString(string s, ref int i)
        {
            Expect(s, ref i, '"');

            var sb = new StringBuilder(32);

            while (true)
            {
                if (i >= s.Length)
                    throw new ParseException("the file ends in the middle of a quoted string - a closing '\"' is missing");

                char c = s[i++];

                if (c == '"') return sb.ToString();

                if (c != '\\') { sb.Append(c); continue; }

                if (i >= s.Length)
                    throw new ParseException("the file ends in the middle of an escape sequence");

                char e = s[i++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        if (i + 4 > s.Length)
                            throw new ParseException($"a \\u escape at offset {i - 2} is cut short by the end of the file");

                        int code;
                        if (!int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber,
                                          CultureInfo.InvariantCulture, out code))
                            throw new ParseException(
                                $"\"\\u{s.Substring(i, 4)}\" at offset {i - 2} is not four hexadecimal digits");

                        sb.Append((char)code);
                        i += 4;
                        break;
                    default:
                        throw new ParseException($"'\\{e}' at offset {i - 2} is not a valid escape sequence");
                }
            }
        }

        private static float ReadNumber(string s, ref int i)
        {
            int start = i;

            if (Peek(s, i) == '-' || Peek(s, i) == '+') i++;

            while (i < s.Length)
            {
                char c = s[i];
                if ((c >= '0' && c <= '9') || c == '.' || c == 'e' || c == 'E' || c == '+' || c == '-') { i++; continue; }
                break;
            }

            if (i == start)
                throw new ParseException($"expected a number at offset {start}, found {Describe(Peek(s, start))}");

            string text = s.Substring(start, i - start);

            // InvariantCulture on the way in as well as on the way out: a file written on an
            // en-US machine and read on a de-DE one must produce the same number, and
            // float.Parse without an explicit culture would not.
            float value;
            if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                throw new ParseException($"\"{text}\" at offset {start} is not a number");

            return value;
        }

        private static bool ReadBool(string s, ref int i)
        {
            char c = Peek(s, i);

            if (c == 't') { ReadLiteral(s, ref i, "true"); return true; }
            if (c == 'f') { ReadLiteral(s, ref i, "false"); return false; }

            // A stray null where a flag belongs reads as false, which for "Protected" is the
            // direction that loses nothing the user cannot re-assert, and for "Camo" is the
            // least-perceived answer (rule 8).
            if (c == 'n') { ReadLiteral(s, ref i, "null"); return false; }

            throw new ParseException($"expected true or false at offset {i}, found {Describe(c)}");
        }

        private static void ReadLiteral(string s, ref int i, string literal)
        {
            if (i + literal.Length > s.Length || string.CompareOrdinal(s, i, literal, 0, literal.Length) != 0)
                throw new ParseException($"expected \"{literal}\" at offset {i}");

            i += literal.Length;
        }

        /// <summary>
        /// Consumes one value of any shape without interpreting it, so an unknown key cannot
        /// derail the parse. Objects and arrays are walked with a depth counter rather than
        /// recursively - a hand-edited file is untrusted input and a deeply nested one must not
        /// be able to overflow the stack.
        /// </summary>
        private static void SkipValue(string s, ref int i)
        {
            SkipWhitespace(s, ref i);
            char c = Peek(s, i);

            if (c == '"') { ReadString(s, ref i); return; }
            if (c == 't') { ReadLiteral(s, ref i, "true"); return; }
            if (c == 'f') { ReadLiteral(s, ref i, "false"); return; }
            if (c == 'n') { ReadLiteral(s, ref i, "null"); return; }

            if (c != '{' && c != '[') { ReadNumber(s, ref i); return; }

            int depth = 0;

            while (i < s.Length)
            {
                char d = s[i];

                if (d == '"') { ReadString(s, ref i); continue; }

                i++;

                if (d == '{' || d == '[') { depth++; continue; }

                if (d == '}' || d == ']')
                {
                    depth--;
                    if (depth == 0) return;
                }
            }

            throw new ParseException("the file ends with an unclosed '{' or '['");
        }
    }
}
