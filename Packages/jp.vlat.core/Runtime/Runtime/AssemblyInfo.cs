using System.Runtime.CompilerServices;

// Player の起動時とビルド時で文書パスの解決を共用する。
[assembly: InternalsVisibleTo("VLat.Editor")]

// 外部textureの読み込み（RuntimeTextureSet）を、EditMode試験から直接検証できるようにする。
[assembly: InternalsVisibleTo("VLat.Tests.Edit")]
[assembly: InternalsVisibleTo("VLat.Editor.NDMF")]
[assembly: InternalsVisibleTo("VLat.Tests.LilToon")]
[assembly: InternalsVisibleTo("VLat.Tests.Ndmf")]
[assembly: InternalsVisibleTo("VLat.Tests.NdmfOptimizers")]
