using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace FurBrains
{
    /// <summary>
    /// Testing tool: runs a folder of recorded speech clips (e.g. children's voices) through the game's speech
    /// recognisers in Play mode and scores how many words each got wrong, overall and by age. The clips stay outside
    /// the Unity project, so recordings never end up in the app or the repository.
    /// </summary>
    /// <remarks>
    /// <b>Setup:</b> put this on a GameObject in a test scene, drag the pet prefab into <c>Settings From</c>, set <c>Test Folder</c>, press Play. Progress shows
    /// in the Inspector; when each recogniser finishes, its summary goes to the Console and a spreadsheet
    /// (<c>results_&lt;recogniser&gt;_&lt;time&gt;.csv</c>) plus <c>results_summary.txt</c> are written into the test folder.
    ///
    /// <b>Same settings as the game:</b> the recognisers are made by the pet prefab's
    /// <see cref="FurBrainConversation.CreateRecognizer"/>, so model folders, threads, tail padding etc. come from its
    /// Inspector. Accuracy on the PC matches the phone (same model files, same settings); only the speed differs, so
    /// the seconds column is PC time, for comparing recognisers with each other only.
    ///
    /// <b>The test folder</b> can be either:
    /// <list type="bullet">
    /// <item>a Kaldi-style folder, as used by speech corpora such as speechocean762 (point at its <c>test</c> or
    /// <c>train</c> folder): <c>wav.scp</c> (clip id → wav path), <c>text</c> (clip id → what was said), and optionally
    /// <c>utt2spk</c> (clip id → speaker) and <c>spk2age</c> (speaker → age), plus speechocean762's pronunciation
    /// scores from <c>resource/scores.json</c> for <c>Min Accuracy</c>;</item>
    /// <item>or your own recordings: wav files plus a <c>clips.tsv</c> with one line per clip:
    /// <c>file.wav&lt;Tab&gt;what was said&lt;Tab&gt;age&lt;Tab&gt;accuracy</c> (age and accuracy optional).</item>
    /// </list>
    /// Each recogniser loads its model once per Play session (they're kept in static fields), so to compare two
    /// Zipformer models, change the prefab's Sherpa Model Folder and press Play again with only Sherpa in the list.
    /// </remarks>
    public class SpeechTestRunner : MonoBehaviour
    {
        // One test clip.
        class Clip
        {
            public string id;
            public string reference; // what was really said
            public int age = -1;     // -1 = not known
            public int accuracy = -1; // pronunciation score 0–10 from the corpus; -1 = not known
            public float[] samples;
            public int frequency;
        }

        // One clip's result for one recogniser.
        class Row
        {
            public Clip clip;
            public string heard;
            public int errors;
            public int words;
            public float seconds;
        }

        // Age bands for the summary: a clip is in the first band whose upper age it doesn't exceed.
        static readonly int[] k_BandMaxAges = { 7, 11, 15, 200 };
        static readonly string[] k_BandNames = { "ages 0-7", "ages 8-11", "ages 12-15", "ages 16+" };

        [SerializeField]
        [Tooltip("The pet prefab (ZiaraPet): its Furbrain Conversation settings are used to make the recognisers.")]
        FurBrainConversation m_SettingsFrom;

        [SerializeField]
        [Tooltip("Folder with the test clips, outside the Unity project: a Kaldi-style folder (wav.scp + text, e.g. " +
                 "speechocean762/test) or wav files plus clips.tsv. Results are written here too.")]
        string m_TestFolder = @"C:\Users\Timta\SpeechTests\speechocean762\test";

        [SerializeField]
        [Tooltip("Recognisers to test, one after another.")]
        FurBrainConversation.Recognizer[] m_Recognizers =
            { FurBrainConversation.Recognizer.Moonshine, FurBrainConversation.Recognizer.Sherpa,
              FurBrainConversation.Recognizer.SherpaLarge };

        [SerializeField, Min(0)]
        [Tooltip("Only clips from speakers at least this old (clips with no age are always included).")]
        int m_MinAge;

        [SerializeField, Min(0)]
        [Tooltip("Only clips from speakers at most this old (clips with no age are always included).")]
        int m_MaxAge = 99;

        [SerializeField, Range(0, 10)]
        [Tooltip("Only clips whose pronunciation was scored at least this (0–10; 0 = no filter). Scores come from " +
                 "speechocean762's resource/scores.json, or a 4th column in clips.tsv. Clips with no score are always " +
                 "included.")]
        int m_MinAccuracy;

        [SerializeField, Min(1)]
        [Tooltip("At most this many clips, picked evenly across the folder (so across speakers), not just the first.")]
        int m_MaxClips = 100;

        [Header("Progress (read only)")]
        [SerializeField]
        string m_Progress = "";

        List<Clip> m_Clips;              // null if loading them failed
        int m_RecognizerIndex = -1;      // into m_Recognizers
        SpeechRecognizer m_Recognizer;   // the one being tested; null between recognisers
        FurBrainConversation.Recognizer m_Kind;
        List<Row> m_Rows;
        int m_ClipIndex;
        bool m_WarmUp;                   // the first clip is run once extra, uncounted, so loading isn't timed
        bool m_Waiting;                  // a clip has been handed over and we're waiting for its text
        float m_StartTime;

        void Start()
        {
            if (m_SettingsFrom == null)
            {
                Debug.LogError("[FurBrains] Speech test: drag the pet prefab into Settings From.", this);
                return;
            }
            m_Clips = LoadClips();
            if (m_Clips == null || m_Clips.Count == 0)
            {
                m_Clips = null;
                return;
            }
            Debug.Log($"[FurBrains] Speech test: {m_Clips.Count} clips from {m_TestFolder}.", this);
        }

        // Moves the test along one step per frame, like the game's other polling code.
        void Update()
        {
            if (m_Clips == null)
                return; // nothing to do (failed, or finished)

            if (m_Recognizer == null)
            {
                StartNextRecognizer();
                return;
            }

            m_Recognizer.Update(); // lets it load and decode in the background

            if (!m_Waiting)
            {
                if (!m_Recognizer.isAvailable || !m_Recognizer.isReady)
                {
                    Debug.LogWarning($"[FurBrains] Speech test: {m_Kind} skipped: {m_Recognizer.notReadyReason}.", this);
                    m_Recognizer = null;
                    return;
                }
                var clip = m_WarmUp ? m_Clips[0] : m_Clips[m_ClipIndex];
                // The same calls the conversation makes for one recording, just with a file instead of a microphone.
                m_Recognizer.Begin();
                if (m_Recognizer.wantsLiveSamples)
                    m_Recognizer.Feed(clip.samples, clip.frequency);
                m_Recognizer.End(clip.samples, clip.frequency, 1);
                m_StartTime = Time.realtimeSinceStartup;
                m_Waiting = true;
                return;
            }

            if (!m_Recognizer.isDone)
                return;

            m_Waiting = false;
            if (m_WarmUp)
            {
                m_WarmUp = false;
                return;
            }
            AddRow(m_Clips[m_ClipIndex], m_Recognizer.result, Time.realtimeSinceStartup - m_StartTime);
            m_ClipIndex++;
            m_Progress = $"{m_Kind}: {m_ClipIndex} / {m_Clips.Count}";
            if (m_ClipIndex >= m_Clips.Count)
            {
                WriteResults();
                m_Recognizer = null;
            }
        }

        void StartNextRecognizer()
        {
            m_RecognizerIndex++;
            if (m_RecognizerIndex >= m_Recognizers.Length)
            {
                m_Progress = "Finished";
                Debug.Log($"[FurBrains] Speech test finished. Results are in {m_TestFolder}.", this);
                m_Clips = null;
                return;
            }
            m_Kind = m_Recognizers[m_RecognizerIndex];
            if (!Enum.IsDefined(typeof(FurBrainConversation.Recognizer), m_Kind))
            {
                // A recogniser that no longer exists (e.g. Whisper, still listed in an older scene): skip it.
                Debug.Log($"[FurBrains] Speech test: skipping recogniser {(int)m_Kind}, which no longer exists.", this);
                StartNextRecognizer();
                return;
            }
            m_Recognizer = m_SettingsFrom.CreateRecognizer(m_Kind);
            m_Rows = new List<Row>();
            m_ClipIndex = 0;
            m_WarmUp = true;
            m_Waiting = false;
            m_Progress = $"{m_Kind}: loading";
        }

        void AddRow(Clip clip, string heard, float seconds)
        {
            var reference = WordErrorRate.Normalise(clip.reference);
            m_Rows.Add(new Row
            {
                clip = clip,
                heard = heard,
                errors = WordErrorRate.CountErrors(reference, WordErrorRate.Normalise(heard)),
                words = reference.Count,
                seconds = seconds,
            });
        }

        // ---------- Results ----------

        void WriteResults()
        {
            var time = DateTime.Now.ToString("yyyyMMdd_HHmm");

            // The spreadsheet: one row per clip.
            var csv = new StringBuilder("id,age,accuracy,reference,heard,errors,words,seconds\n");
            foreach (var row in m_Rows)
            {
                csv.Append(row.clip.id).Append(',')
                   .Append(row.clip.age >= 0 ? row.clip.age.ToString() : "").Append(',')
                   .Append(row.clip.accuracy >= 0 ? row.clip.accuracy.ToString() : "").Append(',')
                   .Append(Quote(row.clip.reference)).Append(',')
                   .Append(Quote(row.heard)).Append(',')
                   .Append(row.errors).Append(',')
                   .Append(row.words).Append(',')
                   .Append(row.seconds.ToString("0.000", CultureInfo.InvariantCulture)).Append('\n');
            }
            var csvPath = Path.Combine(m_TestFolder, $"results_{m_Kind}_{time}.csv");

            // The summary: word accuracy overall and per age band.
            var summary = new StringBuilder();
            summary.Append($"{time}  {m_Kind} ({m_Recognizer.description})\n");
            summary.Append(SummaryLine("all clips", m_Rows));
            for (var band = 0; band < k_BandMaxAges.Length; band++)
            {
                var minAge = band == 0 ? 0 : k_BandMaxAges[band - 1] + 1;
                var rows = m_Rows.FindAll(r => r.clip.age >= minAge && r.clip.age <= k_BandMaxAges[band]);
                if (rows.Count > 0)
                    summary.Append(SummaryLine(k_BandNames[band], rows));
            }
            var unknown = m_Rows.FindAll(r => r.clip.age < 0);
            if (unknown.Count > 0 && unknown.Count < m_Rows.Count)
                summary.Append(SummaryLine("age not known", unknown));

            try
            {
                File.WriteAllText(csvPath, csv.ToString());
                File.AppendAllText(Path.Combine(m_TestFolder, "results_summary.txt"), summary + "\n");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[FurBrains] Speech test: couldn't write the results: {e.Message}", this);
            }
            Debug.Log($"[FurBrains] Speech test results:\n{summary}Details: {csvPath}", this);
        }

        static string SummaryLine(string label, List<Row> rows)
        {
            int errors = 0, words = 0;
            var seconds = 0f;
            foreach (var row in rows)
            {
                errors += row.errors;
                words += row.words;
                seconds += row.seconds;
            }
            // Word accuracy = 100 % minus the word error rate. A recogniser that adds lots of words (e.g. a repeating
            // loop) can make more errors than there are words, so it stops at 0 %; the error count shows the rest.
            var accuracy = words > 0 ? Mathf.Max(0f, 100f - 100f * errors / words) : 0f;
            return $"  {label}: {accuracy:0.0} % word accuracy ({errors} errors / {words} words, {rows.Count} clips), " +
                   $"{seconds / rows.Count:0.00} s per clip on this PC\n";
        }

        // A spreadsheet cell: wrapped in quotes, with quotes inside doubled (the CSV rule).
        static string Quote(string text) => "\"" + (text ?? "").Replace("\"", "\"\"") + "\"";

        // ---------- Loading the clips ----------

        List<Clip> LoadClips()
        {
            if (!Directory.Exists(m_TestFolder))
            {
                Debug.LogError($"[FurBrains] Speech test: folder not found: {m_TestFolder}", this);
                return null;
            }

            if (File.Exists(Path.Combine(m_TestFolder, "wav.scp")))
                return ReadKaldiFolder(out var paths) ? PickAndRead(paths) : null;
            if (File.Exists(Path.Combine(m_TestFolder, "clips.tsv")))
                return ReadTsv(out var tsvPaths) ? PickAndRead(tsvPaths) : null;
            Debug.LogError($"[FurBrains] Speech test: {m_TestFolder} has neither wav.scp nor clips.tsv.", this);
            return null;
        }

        // Both readers fill "paths": each clip (before its audio is read) → its wav path as written in the list.
        bool ReadKaldiFolder(out Dictionary<Clip, string> paths)
        {
            paths = new Dictionary<Clip, string>();
            var wavs = ReadIdFile("wav.scp");
            var texts = ReadIdFile("text");
            var speakers = ReadIdFile("utt2spk");
            var ages = ReadIdFile("spk2age");
            var accuracies = ReadAccuracies();
            foreach (var pair in wavs)
            {
                if (!texts.TryGetValue(pair.Key, out var text))
                    continue;
                var clip = new Clip { id = pair.Key, reference = text };
                if (speakers.TryGetValue(pair.Key, out var speaker) && ages.TryGetValue(speaker, out var age))
                    int.TryParse(age, out clip.age);
                if (accuracies.TryGetValue(pair.Key, out var accuracy))
                    clip.accuracy = accuracy;
                paths[clip] = pair.Value;
            }
            return paths.Count > 0;
        }

        bool ReadTsv(out Dictionary<Clip, string> paths)
        {
            paths = new Dictionary<Clip, string>();
            foreach (var line in File.ReadAllLines(Path.Combine(m_TestFolder, "clips.tsv")))
            {
                var parts = line.Split('\t');
                if (parts.Length < 2 || parts[0].Trim().Length == 0)
                    continue;
                var clip = new Clip { id = Path.GetFileNameWithoutExtension(parts[0].Trim()), reference = parts[1].Trim() };
                if (parts.Length > 2 && !int.TryParse(parts[2].Trim(), out clip.age))
                    clip.age = -1;
                if (parts.Length > 3 && !int.TryParse(parts[3].Trim(), out clip.accuracy))
                    clip.accuracy = -1;
                paths[clip] = parts[0].Trim();
            }
            return paths.Count > 0;
        }

        // A Kaldi file: each line is an id, a space, then the value (the rest of the line). Missing file = empty.
        Dictionary<string, string> ReadIdFile(string fileName)
        {
            var result = new Dictionary<string, string>();
            var path = Path.Combine(m_TestFolder, fileName);
            if (!File.Exists(path))
                return result;
            foreach (var line in File.ReadAllLines(path))
            {
                var trimmed = line.Trim();
                var space = trimmed.IndexOfAny(new[] { ' ', '\t' });
                if (space > 0)
                    result[trimmed.Substring(0, space)] = trimmed.Substring(space + 1).Trim();
            }
            return result;
        }

        /// <summary>
        /// speechocean762's pronunciation scores: clip id → its sentence-level "accuracy" (0–10), read from
        /// <c>scores.json</c> in the test folder or in <c>resource/</c> next to it. Empty if there's no such file.
        /// </summary>
        /// <remarks>
        /// The file is one JSON object of clips, each written as <c>  "000010011": {</c> followed on the next line by
        /// <c>"accuracy": 8</c> (word-level scores come later in each clip, indented further). Unity's JsonUtility
        /// can't read an object keyed by id, so rather than add a JSON library this reads the file line by line: a
        /// clip id line, then the first accuracy after it.
        /// </remarks>
        Dictionary<string, int> ReadAccuracies()
        {
            var result = new Dictionary<string, int>();
            var path = Path.Combine(m_TestFolder, "scores.json");
            if (!File.Exists(path))
            {
                var parent = Directory.GetParent(m_TestFolder);
                path = parent != null ? Path.Combine(parent.FullName, "resource", "scores.json") : "";
                if (!File.Exists(path))
                    return result;
            }

            var clipLine = new Regex("^\\s{2}\"([^\"]+)\"\\s*:\\s*\\{");     // a clip's id, two spaces in
            var accuracyLine = new Regex("^\\s*\"accuracy\"\\s*:\\s*(\\d+)"); // its sentence-level score
            string id = null;
            foreach (var line in File.ReadLines(path))
            {
                var match = clipLine.Match(line);
                if (match.Success)
                {
                    id = match.Groups[1].Value;
                    continue;
                }
                match = accuracyLine.Match(line);
                if (id != null && match.Success)
                {
                    result[id] = int.Parse(match.Groups[1].Value);
                    id = null; // later "accuracy" lines in this clip are per word
                }
            }
            return result;
        }

        // Filters by age and accuracy, picks at most Max Clips evenly spread, and reads their audio.
        List<Clip> PickAndRead(Dictionary<Clip, string> paths)
        {
            var candidates = new List<Clip>();
            foreach (var clip in paths.Keys)
            {
                var ageOk = clip.age < 0 || (clip.age >= m_MinAge && clip.age <= m_MaxAge);
                var accuracyOk = clip.accuracy < 0 || clip.accuracy >= m_MinAccuracy;
                if (ageOk && accuracyOk)
                    candidates.Add(clip);
            }
            candidates.Sort((a, b) => string.CompareOrdinal(a.id, b.id));

            var picked = new List<Clip>();
            var step = Mathf.Max(1f, candidates.Count / (float)m_MaxClips);
            for (var i = 0f; i < candidates.Count && picked.Count < m_MaxClips; i += step)
                picked.Add(candidates[(int)i]);

            var clips = new List<Clip>();
            foreach (var clip in picked)
            {
                var path = FindFile(paths[clip]);
                if (path == null)
                    Debug.LogWarning($"[FurBrains] Speech test: skipped {clip.id}: {paths[clip]} not found.", this);
                else if (!WavFile.TryRead(path, out clip.samples, out clip.frequency, out var error))
                    Debug.LogWarning($"[FurBrains] Speech test: skipped {clip.id}: {error}.", this);
                else
                    clips.Add(clip);
            }
            if (clips.Count == 0)
                Debug.LogError("[FurBrains] Speech test: no clips could be read (check the paths and the age range).", this);
            return clips;
        }

        // Wav paths in a corpus are usually relative to the folder or to the corpus root one level up.
        string FindFile(string path)
        {
            if (Path.IsPathRooted(path))
                return File.Exists(path) ? path : null;
            var here = Path.Combine(m_TestFolder, path);
            if (File.Exists(here))
                return here;
            var parent = Directory.GetParent(m_TestFolder);
            var there = parent != null ? Path.Combine(parent.FullName, path) : null;
            return there != null && File.Exists(there) ? there : null;
        }
    }
}
