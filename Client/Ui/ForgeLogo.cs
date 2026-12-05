using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AionDPS.Ui;

/// <summary>The Aion 2 Forge's anvil (assets/app/forge/anvil.png), the little logo of every title bar (Stacy, 2026-12-05: « tu peux rajouter l'enclume »).
/// Null when the file is missing: the title bars then keep the app icon.</summary>
public static class ForgeLogo
{
    private static ImageSource? _anvil;
    private static bool _tried;

    public static ImageSource? Anvil
    {
        get
        {
            if (_tried)
            {
                return _anvil;
            }

            _tried = true;
            string path = Path.Combine(AppContext.BaseDirectory, "assets", "app", "forge", "anvil.png");
            if (File.Exists(path))
            {
                try
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.UriSource = new Uri(path, UriKind.Absolute);
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    _anvil = bitmap;
                }
                catch (Exception ex) when (ex is IOException or NotSupportedException or InvalidOperationException)
                {
                    _anvil = null;
                }
            }

            return _anvil;
        }
    }
}
