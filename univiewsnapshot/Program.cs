using NETSDKHelper;
using System;
using System.Configuration;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace UniviewSnapshotMinimal
{
    class HiddenWindow
    {
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        public static extern IntPtr CreateWindowEx(
            int dwExStyle,
            string lpClassName,
            string lpWindowName,
            int dwStyle,
            int x,
            int y,
            int nWidth,
            int nHeight,
            IntPtr hWndParent,
            IntPtr hMenu,
            IntPtr hInstance,
            IntPtr lpParam);

        [DllImport("user32.dll")]
        public static extern bool DestroyWindow(IntPtr hWnd);

        const int WS_OVERLAPPEDWINDOW = 0x00CF0000;
        const int WS_VISIBLE = 0x10000000;

        public static IntPtr CreateHiddenWindow()
        {

            IntPtr hwnd = CreateWindowEx(
                0,
                "STATIC",
                "",
                WS_OVERLAPPEDWINDOW,
                0, 0, 1, 1,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero
            );
            return hwnd;
        }

        public static void CloseHiddenWindow(IntPtr hwnd)
        {
            if (hwnd != IntPtr.Zero)
                DestroyWindow(hwnd);
        }
    }

    public class Program
    {
        // snapshot helper removed (unused) - kept code minimal

        static void PrintUsage()
        {
            Console.WriteLine("Usage:");
            Console.WriteLine("  UniviewSnapshotMinimal.exe <IP> <Port> <Username> <Password> <Mode>");
            Console.WriteLine();
            Console.WriteLine("  Mode: LiveView | Ticket");
            Console.WriteLine();
            Console.WriteLine("Behavior:");
            Console.WriteLine("  LiveView  - start live view and take snapshots for 1 minute.");
            Console.WriteLine("  Ticket    - start live view and take snapshots for 3 minutes (no start time selection).");
            Console.WriteLine();
            Console.WriteLine("Examples:");
            Console.WriteLine("  UniviewSnapshotMinimal.exe 192.168.0.10 8000 admin 12345 LiveView");
            Console.WriteLine("  UniviewSnapshotMinimal.exe 192.168.0.10 8000 admin 12345 Ticket");
        }

        public static async Task Main(string[] args)
        {
            Console.WriteLine("Uniview Snapshot Test");

            if (args == null || args.Length < 5)
            {
                Console.WriteLine("Invalid arguments.");
                PrintUsage();
                return;
            }

            int snapshotDelaySeconds = Convert.ToInt32(ConfigurationManager.AppSettings["SnapshotDelaySeconds"]);

            string ip = args[0];

            if (!Int16.TryParse(args[1], out short port))
            {
                Console.WriteLine("Invalid port number.");
                return;
            }

            string username = args[2];
            string password = args[3];

            string mode = args[4];
            if (!string.Equals(mode, "LiveView", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(mode, "Ticket", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Mode must be either LiveView or Ticket.");
                //PrintUsage();
                return;
            }

            // Read configuration from App.config
            string snapshotPath = ConfigurationManager.AppSettings["SnapshotPath"];
            if (string.IsNullOrWhiteSpace(snapshotPath))
            {
                Console.WriteLine("SnapshotPath not configured in App.config (appSettings).");
                return;
            }

            // Ensure directory exists
            try
            {
                Directory.CreateDirectory(snapshotPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine("Failed to create or access snapshot directory: " + ex.Message);
                return;
            }

            IntPtr deviceHandle = IntPtr.Zero;

            try
            {
                // Initialization
                NETDEVSDK.NETDEV_Init();
                Console.WriteLine("SDK Initialized");

                // login
                NETDEV_DEVICE_LOGIN_INFO_S loginInfo = new NETDEV_DEVICE_LOGIN_INFO_S
                {
                    szIPAddr = ip,
                    dwPort = port,
                    szUserName = username,
                    szPassword = password,
                    dwLoginProto = (int)NETDEV_LOGIN_PROTO_E.NETDEV_LOGIN_PROTO_PRIVATE,
                    dwDeviceType = 0,
                    byRes = new byte[256]
                };

                NETDEV_SELOG_INFO_S seLogInfo = new NETDEV_SELOG_INFO_S
                {
                    byRes = new byte[64]
                };

                deviceHandle = NETDEVSDK.NETDEV_Login_V30(ref loginInfo, ref seLogInfo);

                if (deviceHandle == IntPtr.Zero)
                {
                    int err = NETDEVSDK.NETDEV_GetLastError();
                    Console.WriteLine($"Login Failed. Error code: {err}");
                    return;
                }

                Console.WriteLine("Login Successful");

                // We'll attempt CaptureNoPreview once to detect device capability.
                bool supportsNoPreview = false;
                int channelId = 1;
                int streamType = (int)NETDEV_LIVE_STREAM_INDEX_E.NETDEV_LIVE_STREAM_INDEX_AUX;

                try
                {
                    // test filename
                    string testFile = Path.Combine(snapshotPath, "nopreview_test_" + ip.Replace('.', '_') + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".jpg");
                    int testRet = NETDEVSDK.NETDEV_CaptureNoPreview(deviceHandle, channelId, streamType, testFile, (int)NETDEV_PICTURE_FORMAT_E.NETDEV_PICTURE_JPG);
                    if (testRet != NETDEVSDK.FALSE)
                    {
                        supportsNoPreview = true;
                        Console.WriteLine("Device supports CaptureNoPreview. Test file: " + testFile);
                        // if needed compress test file to size cap (best effort)
                        await Task.Run(() => CompressImageToMaxSize(testFile, 25 * 1024));
                    }
                    else
                    {
                        Console.WriteLine("Device does NOT support CaptureNoPreview (or test failed). Error: " + NETDEVSDK.NETDEV_GetLastError());
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Exception during CaptureNoPreview test: " + ex.Message);
                }

                IntPtr playHandle = IntPtr.Zero;
                NETDEV_PREVIEWINFO_S previewInfo = new NETDEV_PREVIEWINFO_S();

                if (!supportsNoPreview)
                {
                    // Prepare preview info and start RealPlay (only if needed)
                    previewInfo = new NETDEV_PREVIEWINFO_S
                    {
                        dwChannelID = channelId,
                        dwStreamType = streamType,
                        dwLinkMode = 0,
                        hPlayWnd = HiddenWindow.CreateHiddenWindow()
                    };

                    playHandle = NETDEVSDK.NETDEV_RealPlay(deviceHandle, ref previewInfo, IntPtr.Zero, IntPtr.Zero);

                    if (playHandle == IntPtr.Zero)
                    {
                        Console.WriteLine("RealPlay failed: " + NETDEVSDK.NETDEV_GetLastError());
                    }
                    else
                    {
                        Console.WriteLine("Live View Started successfully (headless)");
                    }
                }
                else
                {
                    Console.WriteLine("Proceeding without RealPlay (using CaptureNoPreview).");
                }

                // Determine snapshot schedule
                TimeSpan captureDuration;
                DateTime startAt = DateTime.Now; // always start immediately

                if (string.Equals(mode, "LiveView", StringComparison.OrdinalIgnoreCase))
                {
                    // LiveView duration: 1 minute
                    captureDuration = TimeSpan.FromMinutes(1);
                }
                else // Ticket
                {
                    // Ticket duration: 3 minutes (no start-time selection)
                    captureDuration = TimeSpan.FromMinutes(3);
                }

                // Start snapshot task so SDK lifecycle steps are not mixed into snapshot sleeping logic
                Task snapshotTask = Task.Run(async () =>
                {
                    try
                    {
                        // No delayed start; startAt is now
                        DateTime endAt = startAt.Add(captureDuration);
                        Console.WriteLine("Snapshot capture started at: " + DateTime.Now.ToString("o") + " will end at: " + endAt.ToString("o"));

                        while (DateTime.Now < endAt)
                        {
                            try
                            {
                                // produce final JPEG file path
                                string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
                                string finalJpg = Path.Combine(snapshotPath, (supportsNoPreview ? "nopreview_" : "snapshot_") + timestamp + ".jpg");

                                if (supportsNoPreview)
                                {
                                    // Capture directly to JPG, then compress in-place to size cap
                                    int noPrevRet = NETDEVSDK.NETDEV_CaptureNoPreview(deviceHandle, channelId, streamType, finalJpg, (int)NETDEV_PICTURE_FORMAT_E.NETDEV_PICTURE_JPG);
                                    if (noPrevRet == NETDEVSDK.FALSE)
                                    {
                                        Console.WriteLine("CaptureNoPreview failed: " + NETDEVSDK.NETDEV_GetLastError());
                                    }
                                    else
                                    {
                                        // compress to <= 25 KB (best effort)
                                        await Task.Run(() => CompressImageToMaxSize(finalJpg, 25 * 1024));
                                        Console.WriteLine("No-preview snapshot saved: " + finalJpg + " (time: " + DateTime.Now.ToString("o") + ")");
                                    }
                                }
                                else
                                {
                                    // CapturePicture writes BMP — capture to a temp BMP then convert/compress to final JPG
                                    string bmpPath = Path.ChangeExtension(finalJpg, ".bmp");

                                    byte[] snapshotPathBuffer = new byte[NETDEVSDK.NETDEV_LEN_260];
                                    byte[] nameBytes = System.Text.Encoding.Default.GetBytes(bmpPath);
                                    int copyLen = Math.Min(nameBytes.Length, snapshotPathBuffer.Length - 1);
                                    Array.Copy(nameBytes, 0, snapshotPathBuffer, 0, copyLen);
                                    snapshotPathBuffer[copyLen] = 0;

                                    int ret = NETDEVSDK.NETDEV_CapturePicture(
                                        playHandle,
                                        snapshotPathBuffer,
                                        (int)NETDEV_PICTURE_FORMAT_E.NETDEV_PICTURE_BMP
                                    );

                                    if (ret == NETDEVSDK.FALSE)
                                    {
                                        Console.WriteLine("Snapshot failed: " + NETDEVSDK.NETDEV_GetLastError());
                                    }
                                    else
                                    {
                                        // convert/compress bmp -> jpg <= 25KB (best effort)
                                        await Task.Run(() => CompressImageToMaxSize(bmpPath, 25 * 1024, finalJpg));

                                        // delete intermediate BMP
                                        try { File.Delete(bmpPath); } catch { }

                                        Console.WriteLine("Snapshot captured: " + finalJpg + " (time: " + DateTime.Now.ToString("o") + ")");
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine("Exception while capturing snapshot: " + ex.Message);
                            }

                            // Ensure at least 1 second delay between snapshots (user requirement)
                            const int interSnapshotDelayMs = 1000;

                            // Calculate remaining time to end; if not enough time left to wait full delay, exit.
                            TimeSpan remaining = endAt - DateTime.Now;
                            if (remaining <= TimeSpan.Zero)
                                break;

                            if (remaining.TotalMilliseconds <= interSnapshotDelayMs)
                                break;

                            await Task.Delay(interSnapshotDelayMs);
                        }

                        Console.WriteLine("Snapshot capture finished at: " + DateTime.Now.ToString("o"));
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("Snapshot task exception: " + ex);
                    }
                });

                // Await snapshot completion before stopping RealPlay, logout & cleanup
                await snapshotTask;

                // Stop RealPlay (if started)
                if (!supportsNoPreview && playHandle != IntPtr.Zero)
                {
                    NETDEVSDK.NETDEV_StopRealPlay(playHandle);
                    Console.WriteLine("Realplay Stopped");
                    HiddenWindow.CloseHiddenWindow(previewInfo.hPlayWnd);
                }

                // Logout
                NETDEVSDK.NETDEV_Logout(deviceHandle);
                deviceHandle = IntPtr.Zero;
                Console.WriteLine("Logout Successful");
            }
            catch (Exception ex)
            {
                Console.WriteLine("Exception: " + ex);
            }
            finally
            {
                // Cleanup SDK
                NETDEVSDK.NETDEV_Cleanup();
                Console.WriteLine("SDK Cleanup Done");
            }

            Console.WriteLine("Program Finished.");
        }

        // Compress image at sourcePath into targetPath (if targetPath omitted, sourcePath will be overwritten/converted to jpg).
        // Ensures final file is <= maxBytes when possible by adjusting JPEG quality and, if necessary, downscaling.
        private static void CompressImageToMaxSize(string sourcePath, int maxBytes, string targetPath = null)
        {
            if (string.IsNullOrEmpty(targetPath))
                targetPath = Path.ChangeExtension(sourcePath, ".jpg");

            try
            {
                // Read source bytes to avoid file lock issues
                byte[] srcBytes = File.ReadAllBytes(sourcePath);
                using (var srcStream = new MemoryStream(srcBytes))
                using (var srcImage = Image.FromStream(srcStream))
                {
                    ImageCodecInfo jpgEncoder = GetEncoder(ImageFormat.Jpeg);
                    if (jpgEncoder == null)
                    {
                        srcImage.Save(targetPath, ImageFormat.Png);
                        return;
                    }

                    // Try binary search on quality first (without resizing)
                    int bestQuality = TryFindQualityForSize(srcImage, jpgEncoder, maxBytes, out byte[] goodBytes);
                    if (goodBytes != null)
                    {
                        File.WriteAllBytes(targetPath, goodBytes);
                        return;
                    }

                    // If quality alone cannot reach maxBytes, attempt iterative downscale + quality search.
                    // Start downscaling by 90% repeatedly until small enough or a minimum dimension reached.
                    int width = srcImage.Width;
                    int height = srcImage.Height;
                    const int minDimension = 160; // don't scale below this to avoid useless tiny images

                    bool wrote = false;
                    while (width > minDimension && height > minDimension)
                    {
                        width = (int)(width * 0.9);
                        height = (int)(height * 0.9);
                        using (var resized = ResizeImage(srcImage, width, height))
                        {
                            bestQuality = TryFindQualityForSize(resized, jpgEncoder, maxBytes, out goodBytes);
                            if (goodBytes != null)
                            {
                                File.WriteAllBytes(targetPath, goodBytes);
                                wrote = true;
                                break;
                            }
                        }
                    }

                    if (!wrote)
                    {
                        // fallback: write with lowest quality (10) on original image
                        using (var ms = new MemoryStream())
                        {
                            var encParams = new EncoderParameters(1);
                            encParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)10);
                            srcImage.Save(ms, jpgEncoder, encParams);
                            File.WriteAllBytes(targetPath, ms.ToArray());
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // best-effort: if compression fails, attempt to copy original to target (if different)
                try
                {
                    if (!string.Equals(sourcePath, targetPath, StringComparison.OrdinalIgnoreCase))
                        File.Copy(sourcePath, targetPath, true);
                }
                catch { }
                Console.WriteLine("Warning: image compression failed for " + sourcePath + " : " + ex.Message);
            }
        }

        // Tries to find a JPEG quality that produces <= maxBytes. Returns chosen quality and out bytes if successful.
        // Returns -1 and null bytes if not found.
        private static int TryFindQualityForSize(Image image, ImageCodecInfo jpgEncoder, int maxBytes, out byte[] goodBytes)
        {
            goodBytes = null;
            int low = 10;
            int high = 95;
            int foundQuality = -1;

            while (low <= high)
            {
                int mid = (low + high) / 2;
                using (var ms = new MemoryStream())
                {
                    var encParams = new EncoderParameters(1);
                    encParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)mid);
                    image.Save(ms, jpgEncoder, encParams);

                    if (ms.Length <= maxBytes)
                    {
                        // acceptable, try higher quality
                        foundQuality = mid;
                        goodBytes = ms.ToArray();
                        low = mid + 1;
                    }
                    else
                    {
                        high = mid - 1;
                    }
                }
            }

            return foundQuality;
        }

        private static Bitmap ResizeImage(Image src, int width, int height)
        {
            var dest = new Bitmap(width, height);
            using (var g = Graphics.FromImage(dest))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighQuality;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                g.DrawImage(src, 0, 0, width, height);
            }
            return dest;
        }

        private static ImageCodecInfo GetEncoder(ImageFormat format)
        {
            return ImageCodecInfo.GetImageEncoders().FirstOrDefault(codec => codec.FormatID == format.Guid);
        }
    }
}