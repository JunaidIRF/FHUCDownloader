// This file is subject to the terms and conditions defined
// in file 'LICENSE', which is part of this source code package.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using SteamKit2;

namespace DepotDownloader
{
    static class Util
    {
        public static string GetSteamOS()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return "windows";
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                return "macos";
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                return "linux";
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.FreeBSD))
            {
                // Return linux as freebsd steam client doesn't exist yet
                return "linux";
            }

            return "unknown";
        }

        public static string GetSteamArch()
        {
            return Environment.Is64BitOperatingSystem ? "64" : "32";
        }

        public static string ReadPassword()
        {
            ConsoleKeyInfo keyInfo;
            var password = new StringBuilder();

            do
            {
                keyInfo = Console.ReadKey(true);

                if (keyInfo.Key == ConsoleKey.Backspace)
                {
                    if (password.Length > 0)
                    {
                        password.Remove(password.Length - 1, 1);
                        Console.Write("\b \b");
                    }

                    continue;
                }

                /* Printable ASCII characters only */
                var c = keyInfo.KeyChar;
                if (c >= ' ' && c <= '~')
                {
                    password.Append(c);
                    Console.Write('*');
                }
            } while (keyInfo.Key != ConsoleKey.Enter);

            return password.ToString();
        }

        // Validate a file against Steam3 Chunk data
        public static List<DepotManifest.ChunkData> ValidateSteam3FileChecksums(FileStream fs, DepotManifest.ChunkData[] chunkdata)
        {
            var neededChunks = new List<DepotManifest.ChunkData>();

            foreach (var data in chunkdata)
            {
                // FHU: Pause / close stops a check inside a big file too (a 2.5 GB file takes ~15 s on a hard drive).
                // Checking only reads; a file not confirmed in the journal is checked again next time.
                ContentDownloader.FhuCancel.ThrowIfCancellationRequested();
                fs.Seek((long)data.Offset, SeekOrigin.Begin);

                var adler = AdlerHash(fs, (int)data.UncompressedLength);
                System.Threading.Interlocked.Add(ref ContentDownloader.FhuCheckedBytes, data.UncompressedLength); // FHU
                if (!adler.SequenceEqual(BitConverter.GetBytes(data.Checksum)))
                {
                    neededChunks.Add(data);
                }
            }

            return neededChunks;
        }

        /// <summary>
        /// FHU: the same checksum as <see cref="AdlerHashByteByByte"/> (Steam's Adler-32 variant: starts at 0, not 1),
        /// read in blocks of up to 1 MB and summed with the modulo deferred (standard Adler-32 NMAX: 5552 bytes can't
        /// overflow 32 bits), instead of one ReadByte call and two divisions per byte. Checking an existing 115 GB install
        /// was CPU bound at ~80 MB/s; now it's disk bound. Past the end of the stream it does what the original does
        /// (ReadByte's -1 taken as 0xFFFFFFFF, in 32-bit arithmetic), so short files give the very same results.
        /// </summary>
        public static byte[] AdlerHash(Stream stream, int length)
        {
            const uint Mod = 65521;
            const int NMax = 5552;
            uint a = 0, b = 0;
            var buf = System.Buffers.ArrayPool<byte>.Shared.Rent(Math.Max(1, Math.Min(length, 1 << 20)));
            try
            {
                var left = length;
                while (left > 0)
                {
                    var n = stream.Read(buf, 0, Math.Min(left, buf.Length));
                    if (n <= 0) break;
                    left -= n;
                    var i = 0;
                    while (i < n)
                    {
                        var end = Math.Min(n, i + NMax);
                        for (; i < end; i++)
                        {
                            a += buf[i];
                            b += a;
                        }
                        a %= Mod;
                        b %= Mod;
                    }
                }
                // the original, past the end of the stream
                for (; left > 0; left--)
                {
                    a = unchecked(a + 0xFFFFFFFFu) % Mod;
                    b = (b + a) % Mod;
                }
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(buf);
            }
            return BitConverter.GetBytes(a | (b << 16));
        }

        /// <summary>FHU: compares <see cref="AdlerHash"/> with the original on random data, short reads and short files; returns a report.</summary>
        public static string FhuAdlerSelfTest()
        {
            var rnd = new Random(1234);
            var report = new System.Text.StringBuilder();
            var fails = 0;
            foreach (var size in new[] { 0, 1, 2, 5551, 5552, 5553, 11104, 65536, 1048576, 1048577, 3 * 1048576 + 17 })
            {
                var data = new byte[size];
                rnd.NextBytes(data);
                if (size > 10) Array.Fill(data, (byte)0xFF, 0, Math.Min(size, 20000)); // worst case for overflow: all 0xFF
                foreach (var ask in new[] { size, size + 1, size + 100 }) // + reading past the end
                {
                    var x = AdlerHash(new MemoryStream(data), ask);
                    var y = AdlerHashByteByByte(new MemoryStream(data), ask);
                    if (!x.AsSpan().SequenceEqual(y)) { fails++; report.AppendLine($"MISMATCH size {size} length {ask}"); }
                }
            }
            // a stream that returns few bytes per Read (like a slow pipe)
            var d2 = new byte[200000];
            rnd.NextBytes(d2);
            if (!AdlerHash(new TrickleStream(d2), d2.Length).AsSpan().SequenceEqual(AdlerHashByteByByte(new MemoryStream(d2), d2.Length)))
            {
                fails++;
                report.AppendLine("MISMATCH short reads");
            }
            // speed on 64 MB
            var big = new byte[64 << 20];
            rnd.NextBytes(big);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (var o = 0; o < big.Length; o += 1 << 20) AdlerHash(new MemoryStream(big, o, 1 << 20), 1 << 20);
            var fast = sw.Elapsed.TotalSeconds;
            sw.Restart();
            for (var o = 0; o < big.Length; o += 1 << 20) AdlerHashByteByByte(new MemoryStream(big, o, 1 << 20), 1 << 20);
            var slow = sw.Elapsed.TotalSeconds;
            report.AppendLine($"speed: new {64 / fast:0} MB/s, original {64 / slow:0} MB/s ({slow / fast:0.0}x)");
            report.AppendLine(fails == 0 ? "identical results in every case" : $"{fails} MISMATCHES");
            return report.ToString();
        }

        sealed class TrickleStream(byte[] data) : MemoryStream(data)
        {
            public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 7));
        }

        /// <summary>The original implementation, kept as the reference for <see cref="FhuAdlerSelfTest"/>.</summary>
        static byte[] AdlerHashByteByByte(Stream stream, int length)
        {
            uint a = 0, b = 0;
            for (var i = 0; i < length; i++)
            {
                var c = (uint)stream.ReadByte();

                a = (a + c) % 65521;
                b = (b + a) % 65521;
            }

            return BitConverter.GetBytes(a | (b << 16));
        }

        public static byte[] FileSHAHash(string filename)
        {
            using (var fs = File.Open(filename, FileMode.Open))
            using (var sha = SHA1.Create())
            {
                var output = sha.ComputeHash(fs);

                return output;
            }
        }

        public static DepotManifest LoadManifestFromFile(string directory, uint depotId, ulong manifestId, bool badHashWarning)
        {
            // Try loading Steam format manifest first.
            var filename = Path.Combine(directory, string.Format("{0}_{1}.manifest", depotId, manifestId));

            if (File.Exists(filename))
            {
                byte[] expectedChecksum;

                try
                {
                    expectedChecksum = File.ReadAllBytes(filename + ".sha");
                }
                catch (IOException)
                {
                    expectedChecksum = null;
                }

                var currentChecksum = FileSHAHash(filename);

                if (expectedChecksum != null && expectedChecksum.SequenceEqual(currentChecksum))
                {
                    return DepotManifest.LoadFromFile(filename);
                }
                else if (badHashWarning)
                {
                    Console.WriteLine("Manifest {0} on disk did not match the expected checksum.", manifestId);
                }
            }

            // Try converting legacy manifest format.
            filename = Path.Combine(directory, string.Format("{0}_{1}.bin", depotId, manifestId));

            if (File.Exists(filename))
            {
                byte[] expectedChecksum;

                try
                {
                    expectedChecksum = File.ReadAllBytes(filename + ".sha");
                }
                catch (IOException)
                {
                    expectedChecksum = null;
                }

                byte[] currentChecksum;
                var oldManifest = ProtoManifest.LoadFromFile(filename, out currentChecksum);

                if (oldManifest != null && (expectedChecksum == null || !expectedChecksum.SequenceEqual(currentChecksum)))
                {
                    oldManifest = null;

                    if (badHashWarning)
                    {
                        Console.WriteLine("Manifest {0} on disk did not match the expected checksum.", manifestId);
                    }
                }

                if (oldManifest != null)
                {
                    return oldManifest.ConvertToSteamManifest(depotId);
                }
            }

            return null;
        }

        public static bool SaveManifestToFile(string directory, DepotManifest manifest)
        {
            try
            {
                var filename = Path.Combine(directory, string.Format("{0}_{1}.manifest", manifest.DepotID, manifest.ManifestGID));
                manifest.SaveToFile(filename);
                File.WriteAllBytes(filename + ".sha", FileSHAHash(filename));
                return true; // If serialization completes without throwing an exception, return true
            }
            catch (Exception)
            {
                return false; // Return false if an error occurs
            }
        }

        public static byte[] DecodeHexString(string hex)
        {
            if (hex == null)
                return null;

            var chars = hex.Length;
            var bytes = new byte[chars / 2];

            for (var i = 0; i < chars; i += 2)
                bytes[i / 2] = Convert.ToByte(hex.Substring(i, 2), 16);

            return bytes;
        }

        /// <summary>
        /// Decrypts using AES/ECB/PKCS7
        /// </summary>
        public static byte[] SymmetricDecryptECB(byte[] input, byte[] key)
        {
            using var aes = Aes.Create();
            aes.BlockSize = 128;
            aes.KeySize = 256;
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.PKCS7;

            using var aesTransform = aes.CreateDecryptor(key, null);
            var output = aesTransform.TransformFinalBlock(input, 0, input.Length);

            return output;
        }
    }
}
