using System.IO;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;

namespace CustomRemoteKey
{
    public class Util
    {
        public static BitmapImage ToBitmapImage(byte[] imageData)
        {
            if (imageData == null || imageData.Length == 0) return null;
            var image = new BitmapImage();
            using (var mem = new MemoryStream(imageData))
            {
                mem.Position = 0;
                image.BeginInit();
                image.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.UriSource = null;
                image.StreamSource = mem;
                image.EndInit();
            }
            image.Freeze();
            return image;
        }

        public static byte[] Hash(byte[] data)
        {
            byte[] hashData;
            using (var sha256 = SHA256.Create())
            {
                hashData = sha256.ComputeHash(data);
            }
            return hashData;
        }
    }
}
