using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace FurBrains
{
    /// <summary>
    /// Makes a speech model folder from StreamingAssets readable as ordinary files, which sherpa-onnx needs.
    /// </summary>
    /// <remarks>
    /// On Android, StreamingAssets stay packed inside the app (the APK is a zip file), so native code can't open them
    /// by path. The first run copies each file out to the app's data folder with <c>UnityWebRequest</c> (which can read
    /// inside the APK), one file at a time, and writes a <c>copied.txt</c> marker so later runs skip the copy. In the
    /// Editor the files are used straight from StreamingAssets.
    ///
    /// Call <see cref="Update"/> every frame until <see cref="isDone"/>; then <see cref="folder"/> is where the files
    /// are, unless <see cref="failed"/>. A plain class shared by the sherpa recognisers (each keeps one in a static
    /// field, so the copy happens once per app run).
    /// </remarks>
    public class ModelFolderCopy
    {
        readonly string m_ModelFolder; // inside StreamingAssets, e.g. "Sherpa/moonshine-tiny-en"
        readonly string[] m_Files;
        int m_Index;                   // next file to copy
        UnityWebRequest m_Request;     // the copy in progress

        /// <summary>The folder the model files can be read from.</summary>
        public string folder { get; }

        /// <summary>True once every file is ready (or copying failed).</summary>
        public bool isDone { get; private set; }

        /// <summary>True if a file couldn't be copied or is missing; <see cref="error"/> says why.</summary>
        public bool failed => error != null;

        public string error { get; private set; }

        public ModelFolderCopy(string modelFolder, string[] files)
        {
            m_ModelFolder = modelFolder;
            m_Files = files;
#if UNITY_ANDROID && !UNITY_EDITOR
            folder = Path.Combine(Application.persistentDataPath, modelFolder);
            // The marker names the folder, so a different model is copied again.
            isDone = File.Exists(Path.Combine(folder, "copied.txt"));
            if (!isDone)
                Directory.CreateDirectory(folder);
#else
            folder = Path.Combine(Application.streamingAssetsPath, modelFolder);
            isDone = true;
#endif
            if (isDone)
                CheckFiles();
        }

        public void Update()
        {
            if (isDone)
                return;

            if (m_Request == null)
            {
                if (m_Index >= m_Files.Length)
                {
                    File.WriteAllText(Path.Combine(folder, "copied.txt"), m_ModelFolder);
                    isDone = true;
                    CheckFiles();
                    return;
                }
                var source = Path.Combine(Application.streamingAssetsPath, m_ModelFolder, m_Files[m_Index]);
                m_Request = UnityWebRequest.Get(source);
                m_Request.SendWebRequest();
            }
            else if (m_Request.isDone)
            {
                if (m_Request.result == UnityWebRequest.Result.Success)
                {
                    File.WriteAllBytes(Path.Combine(folder, m_Files[m_Index]), m_Request.downloadHandler.data);
                    m_Index++;
                }
                else
                {
                    error = $"couldn't copy {m_Files[m_Index]} out of the app ({m_Request.error})";
                    isDone = true;
                }
                m_Request.Dispose();
                m_Request = null;
            }
        }

        /// <summary>The full path of one of the model's files.</summary>
        public string PathOf(string file) => Path.Combine(folder, file);

        // sherpa's C# wrapper doesn't report a failed load (it would crash later), so check the files first.
        void CheckFiles()
        {
            foreach (var file in m_Files)
            {
                if (!File.Exists(PathOf(file)))
                {
                    error = $"model file missing: {PathOf(file)}";
                    return;
                }
            }
        }
    }
}
