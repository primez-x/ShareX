#region License Information (GPL v3)

/*
    ShareX - A program that allows you to take screenshots and share any file type
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

using Microsoft.Data.Sqlite;
using SkiaSharp;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using ApplicationFiles = ShareX.ImageEditor.Tests.WindowsApplicationSmokeTests.ApplicationFiles;

namespace ShareX.ImageEditor.Tests;

[Collection("Windows application verification")]
public sealed class WindowsApplicationUploadTests
{
    [WindowsApplicationSmokeFact]
    public Task BinaryUploadCompletesAndPersistsHistoryBeforeAutomaticExit() => VerifyUploadAsync(false);

    [WindowsApplicationSmokeFact]
    public Task ImageUploadCompletesAndPersistsHistoryBeforeAutomaticExit() => VerifyUploadAsync(true);

    private static async Task VerifyUploadAsync(bool image)
    {
        if (!OperatingSystem.IsWindows()) return;
        using ApplicationFiles files = new();
        byte[] payload = CreatePayload(image);
        string path = Path.Combine(files.DirectoryPath, image ? "synthetic image 背景.png" : "synthetic payload 背景.bin");
        File.WriteAllBytes(path, payload);
        string sharedFolder = Path.Combine(files.DirectoryPath, "shared folder");
        ConfigureSharedFolderUpload(files, sharedFolder);

        string log = await files.RunAsync(image ? "windows-application-image-upload.log" : "windows-application-binary-upload.log",
            path, "-portable", "-multi", "-silent", "-NoHotkeys", "-AutoClose");
        string uploaded = Assert.Single(Directory.GetFiles(sharedFolder));
        Assert.Equal(Path.GetFileName(path), Path.GetFileName(uploaded));
        Assert.Equal(payload, File.ReadAllBytes(uploaded));
        Assert.Equal(payload, File.ReadAllBytes(path));
        Assert.Contains("Task completed. File name: " + Path.GetFileName(path), log);
        Assert.DoesNotContain("Task failed.", log);
        Assert.Contains("ShareX closed.", log);
        VerifyHistory(files, path, uploaded, image);
        using (FileStream source = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(payload.Length, source.Length);
        using (FileStream history = File.Open(Path.Combine(files.SettingsPath, "History.db"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.True(history.Length > 0);
    }

    private static byte[] CreatePayload(bool image)
    {
        if (!image) return Enumerable.Range(0, 65537).Select(index => (byte)(index * 73 + 19)).ToArray();
        using SKBitmap bitmap = new(7, 5, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        bitmap.Erase(new SKColor(17, 83, 211, 190));
        bitmap.SetPixel(0, 0, SKColors.Red);
        bitmap.SetPixel(6, 4, SKColors.Blue);
        using SKImage pixels = SKImage.FromBitmap(bitmap);
        using SKData png = pixels.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private static void ConfigureSharedFolderUpload(ApplicationFiles files, string sharedFolder)
    {
        string settingsPath = Path.Combine(files.SettingsPath, "ApplicationConfig.json");
        JsonObject settings = JsonNode.Parse(File.ReadAllText(settingsPath))!.AsObject();
        settings["DisableUpload"] = false;
        settings["MaxUploadFailRetry"] = 0;
        settings["TrayIconProgressEnabled"] = false;
        settings["TaskbarProgressEnabled"] = false;
        settings["HistorySaveTasks"] = true;
        settings["HistoryCheckURL"] = true;
        settings["ProxySettings"] = new JsonObject { ["ProxyMethod"] = "None" };
        settings["DefaultTaskSettings"] = JsonNode.Parse("""
            {
              "AfterCaptureJob": "None", "AfterUploadJob": "None",
              "ImageDestination": "FileUploader", "ImageFileDestination": "SharedFolder",
              "TextDestination": "FileUploader", "TextFileDestination": "SharedFolder",
              "FileDestination": "SharedFolder", "ExternalPrograms": [],
              "GeneralSettings": {
                "PlaySoundAfterCapture": false, "PlaySoundAfterUpload": false, "PlaySoundAfterAction": false,
                "ShowToastNotificationAfterTaskCompleted": false
              },
              "UploadSettings": { "FileUploadUseNamePattern": false, "UploaderFilters": [] },
              "AdvancedSettings": { "ProcessImagesDuringFileUpload": false }
            }
            """);
        File.WriteAllText(settingsPath, settings.ToJsonString());
        File.WriteAllText(Path.Combine(files.SettingsPath, "UploadersConfig.json"), JsonSerializer.Serialize(new
        {
            LocalhostSelectedFiles = 0,
            LocalhostSelectedImages = 0,
            LocalhostSelectedText = 0,
            LocalhostAccountList = new[] { new { Name = "Local fixture", LocalhostRoot = sharedFolder } }
        }));
    }

    private static void VerifyHistory(ApplicationFiles files, string source, string uploaded, bool image)
    {
        SqliteConnectionStringBuilder connectionString = new()
        {
            DataSource = Path.Combine(files.SettingsPath, "History.db"), Mode = SqliteOpenMode.ReadOnly, Pooling = false
        };
        using SqliteConnection connection = new(connectionString.ToString());
        connection.Open();
        using (SqliteCommand integrity = connection.CreateCommand())
        {
            integrity.CommandText = "PRAGMA integrity_check;";
            Assert.Equal("ok", integrity.ExecuteScalar());
        }
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT FileName, FilePath, URL, Type FROM History;";
        using SqliteDataReader reader = command.ExecuteReader();
        Assert.True(reader.Read(), "The completed CLI upload must be saved before automatic shutdown.");
        Assert.Equal(Path.GetFileName(source), reader.GetString(0));
        Assert.Equal(source, reader.GetString(1));
        Assert.Equal(uploaded, new Uri(reader.GetString(2)).LocalPath);
        Assert.Equal(image ? "Image" : "File", reader.GetString(3));
        Assert.False(reader.Read(), "Each isolated run must save exactly one history row.");
    }
}
