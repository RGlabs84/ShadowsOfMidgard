using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace ShadowsOfMidgard
{
    /// <summary>
    /// Loads SoM's UI sprites from EMBEDDED RESOURCES ONLY.
    ///
    /// =====================================================================================
    /// WHAT v1 DID, AND WHY EVERY PART OF IT IS GONE
    /// =====================================================================================
    /// v1's loader had two entry points with OPPOSITE precedence - one preferred a file on disk,
    /// the other preferred the embedded copy - sharing a single cache keyed by the short filename.
    /// Whichever ran first won for both. That alone is a bug you cannot reason about.
    ///
    /// The disk path was worse than merely redundant:
    ///
    ///   * It READ from BepInEx\plugins\ShadowsOfMidgard\Assets\eye.png, so a stale or corrupt file
    ///     left over from an older install silently replaced the shipped art, and no log line said
    ///     which one had won.
    ///   * It WROTE, unconditionally, whenever the embedded resource resolved:
    ///     Directory.CreateDirectory(...) followed by File.WriteAllBytes(...). A UI build path that
    ///     creates directories and writes files into the plugin folder is a filesystem side effect
    ///     nobody reading "load a sprite" would expect, it fails on a read-only or
    ///     permission-restricted install, and it means the mod's own folder differs from what the
    ///     package manager put there - which breaks update detection and integrity checking.
    ///
    /// The plan's requirement is one line: "Embedded PNG only; no disk path, no disk write." There
    /// is no System.IO file access in this class. The only IO type used is Stream, to read the
    /// manifest resource out of the already-loaded assembly.
    ///
    /// =====================================================================================
    /// NEGATIVE CACHING, WHICH v1 ALSO LACKED
    /// =====================================================================================
    /// v1 cached successes but not failures, so a missing resource re-ran the full manifest scan on
    /// every call - and its callers called from a per-frame path. A failure here is permanent by
    /// nature (the assembly's manifest does not change at runtime), so it is cached as a null and
    /// the error is logged exactly once.
    /// </summary>
    public static class SpriteLoader
    {
        // Null is a CACHED FAILURE, not an absent entry. ContainsKey distinguishes the two.
        private static readonly Dictionary<string, Sprite> _cache =
            new Dictionary<string, Sprite>(4, StringComparer.Ordinal);

        /// <summary>
        /// The eye icon's short name. The build embeds <c>Assets\eye.png</c>, which MSBuild mangles
        /// into a logical name like <c>ShadowsOfMidgard.Assets.eye.png</c> - so the lookup below
        /// tries the exact name first and then falls back to a suffix match, rather than hardcoding
        /// a mangling rule that depends on RootNamespace staying what it is today.
        /// </summary>
        public const string EyeIcon = "eye.png";

        /// <summary>
        /// The sprite for <paramref name="resourceName"/>, or null if it could not be loaded.
        /// Never throws. A null return is cached, logged once, and means the caller should render
        /// without art rather than retry.
        /// </summary>
        public static Sprite Load(string resourceName)
        {
            if (string.IsNullOrEmpty(resourceName)) return null;

            if (_cache.TryGetValue(resourceName, out Sprite cached)) return cached;

            Sprite sprite = null;

            try
            {
                byte[] bytes = ReadResource(resourceName);
                if (bytes != null)
                {
                    Texture2D tex = Decode(bytes);
                    if (tex != null)
                    {
                        sprite = Sprite.Create(tex,
                                               new Rect(0f, 0f, tex.width, tex.height),
                                               new Vector2(0.5f, 0.5f));
                        sprite.name = resourceName;
                    }
                }
            }
            catch (Exception ex)
            {
                ShadowsOfMidgard.Log?.LogError($"[SoM/UI] failed to load embedded sprite '{resourceName}': {ex}");
            }

            if (sprite == null)
                ShadowsOfMidgard.Log?.LogWarning(
                    $"[SoM/UI] embedded sprite '{resourceName}' is unavailable; the HUD will draw " +
                    "an untextured quad. This is cosmetic and is not retried.");

            _cache[resourceName] = sprite;
            return sprite;
        }

        private static byte[] ReadResource(string resourceName)
        {
            // This assembly only. The resource is compiled into it, so searching further would only
            // ever find another mod's asset that happens to share a filename.
            Assembly asm = Assembly.GetExecutingAssembly();

            string resolved = resourceName;
            Stream stream = asm.GetManifestResourceStream(resourceName);

            if (stream == null)
            {
                // The expected path: "eye.png" does not match "ShadowsOfMidgard.Assets.eye.png"
                // exactly, so the suffix scan is what actually fires.
                string[] names = asm.GetManifestResourceNames();
                for (int i = 0; i < names.Length; i++)
                {
                    if (!names[i].EndsWith(resourceName, StringComparison.OrdinalIgnoreCase)) continue;
                    resolved = names[i];
                    stream = asm.GetManifestResourceStream(names[i]);
                    break;
                }
            }

            if (stream == null)
            {
                // v1 assigned the resolved name to a local and never read it, so a bug report could
                // never say WHICH resource had been found or what the manifest actually contained.
                ShadowsOfMidgard.Log?.LogError(
                    $"[SoM/UI] no embedded resource matching '{resourceName}'. Manifest contains: " +
                    string.Join(", ", asm.GetManifestResourceNames()));
                return null;
            }

            using (stream)
            {
                long length = stream.Length;
                if (length <= 0L || length > int.MaxValue) return null;

                var buffer = new byte[length];

                // Read in a loop. Stream.Read is permitted to return fewer bytes than asked for, and
                // a single call that happens to work for every PNG shipped today is a latent bug the
                // day one is large enough to be chunked.
                int offset = 0;
                while (offset < buffer.Length)
                {
                    int read = stream.Read(buffer, offset, buffer.Length - offset);
                    if (read <= 0) break;
                    offset += read;
                }

                if (offset != buffer.Length)
                {
                    ShadowsOfMidgard.Log?.LogError(
                        $"[SoM/UI] short read on embedded resource '{resolved}': {offset}/{buffer.Length} bytes.");
                    return null;
                }

                return buffer;
            }
        }

        // ImageConversion.LoadImage lives in a separate Unity module assembly that this project does
        // not reference, so it is reached by reflection - v1's approach, kept, because it is the
        // correct one. The MethodInfo is resolved once.
        private static MethodInfo _loadImage;
        private static bool _loadImageResolved;

        private static Texture2D Decode(byte[] png)
        {
            if (!_loadImageResolved)
            {
                _loadImageResolved = true;
                _loadImage = ResolveLoadImage();
            }

            if (_loadImage == null)
            {
                ShadowsOfMidgard.Log?.LogError(
                    "[SoM/UI] UnityEngine.ImageConversion.LoadImage could not be resolved; " +
                    "no embedded texture can be decoded on this runtime.");
                return null;
            }

            // 2x2 is a placeholder - LoadImage resizes the texture to the PNG's real dimensions.
            // mipChain: false, because a screen-space UI sprite is never minified.
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false)
            {
                // v1 set neither, taking Unity's defaults - and the default wrap mode is Repeat,
                // which bleeds the opposite edge into a sprite with a soft alpha border. Clamp is
                // what a UI sprite wants.
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            object[] args = _loadImage.GetParameters().Length == 3
                ? new object[] { tex, png, false }   // markNonReadable: false
                : new object[] { tex, png };

            object ok = _loadImage.Invoke(null, args);

            // v1 discarded this return value, so a corrupt PNG was silently treated as a success and
            // produced a 2x2 magenta-ish quad with no explanation anywhere in the log.
            if (ok is bool decoded && !decoded)
            {
                ShadowsOfMidgard.Log?.LogError("[SoM/UI] embedded PNG failed to decode.");
                UnityEngine.Object.Destroy(tex);
                return null;
            }

            return tex;
        }

        private static MethodInfo ResolveLoadImage()
        {
            try
            {
                Type conv = typeof(Texture2D).Assembly.GetType("UnityEngine.ImageConversion");

                if (conv == null)
                {
                    Assembly module = Assembly.Load("UnityEngine.ImageConversionModule");
                    conv = module?.GetType("UnityEngine.ImageConversion");
                }

                if (conv == null) return null;

                return conv.GetMethod("LoadImage", new[] { typeof(Texture2D), typeof(byte[]), typeof(bool) })
                    ?? conv.GetMethod("LoadImage", new[] { typeof(Texture2D), typeof(byte[]) });
            }
            catch (Exception ex)
            {
                ShadowsOfMidgard.Log?.LogError($"[SoM/UI] resolving ImageConversion.LoadImage threw: {ex}");
                return null;
            }
        }

        /// <summary>Drops the cache. Teardown only - the sprites themselves are owned by Unity and
        /// are collected with the textures they wrap.</summary>
        public static void Clear() => _cache.Clear();
    }
}
