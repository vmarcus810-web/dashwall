using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VideoWall3x2
{
    [JsonConverter(typeof(JsonStringEnumConverter<ContentType>))]
    public enum ContentType
    {
        Web,
        Video
    }

    public class DashboardConfig
    {
        public string Name { get; set; } = string.Empty;

        // Web: URL da página. Video: caminho do arquivo (absoluto ou
        // relativo à pasta do executável) ou URL http(s).
        public string Url { get; set; } = string.Empty;

        public bool Enabled { get; set; } = true;
        public ContentType Type { get; set; } = ContentType.Web;

        // Só para Web
        public int Zoom { get; set; } = 100;

        // Só para Video
        public bool Loop { get; set; } = true;
        public int Speed { get; set; } = 100;   // % da velocidade normal
        public bool Muted { get; set; } = true;

        /// <summary>
        /// Converte Url em Uri, resolvendo caminhos relativos de vídeo
        /// a partir da pasta do executável.
        /// </summary>
        public Uri? ResolveUri()
        {
            if (Type == ContentType.Video &&
                !Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                string path = Path.IsPathRooted(Url)
                    ? Url
                    : Path.Combine(AppContext.BaseDirectory, Url);

                return File.Exists(path) ? new Uri(path) : null;
            }

            return Uri.TryCreate(Url, UriKind.Absolute, out var uri) ? uri : null;
        }
    }

    /// <summary>
    /// Área da parede (um ou mais monitores) que exibe um dashboard.
    /// </summary>
    public class WallTile
    {
        public int Row { get; set; }
        public int Column { get; set; }
        public int RowSpan { get; set; } = 1;
        public int ColumnSpan { get; set; } = 1;
        public string Dashboard { get; set; } = string.Empty;
    }

    /// <summary>
    /// Grade de áreas: a parede inteira ou a tela de um monitor.
    /// </summary>
    public interface IGridLayout
    {
        int Rows { get; set; }
        int Columns { get; set; }
        List<WallTile> Tiles { get; set; }
    }

    /// <summary>
    /// Layout de um monitor físico (modo janela por monitor). Um monitor
    /// pode mostrar um único dashboard (grade 1x1) ou ser dividido em grade,
    /// por exemplo quando alimenta várias TVs por um splitter.
    /// </summary>
    public class MonitorAssignment : IGridLayout
    {
        public string DeviceName { get; set; } = string.Empty;

        public int Rows { get; set; } = 1;
        public int Columns { get; set; } = 1;
        public List<WallTile> Tiles { get; set; } = new();

        // Formato antigo (v1.1 ou anterior): um dashboard por monitor.
        // Lido só para migrar para Tiles.
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Dashboard { get; set; }
    }

    public class VideoWallSettings : IGridLayout
    {
        public const int MaxSize = 8;

        public int RefreshMinutes { get; set; } = 5;

        // Linhas x colunas de monitores físicos
        public int Rows { get; set; } = 2;
        public int Columns { get; set; } = 2;

        // true = janela cobre todos os monitores; false = só o principal
        public bool SpanAllMonitors { get; set; } = true;

        // true = abre uma janela em tela cheia em cada monitor
        public bool WindowPerMonitor { get; set; }

        public List<DashboardConfig> Dashboards { get; set; } = new();
        public List<WallTile> Tiles { get; set; } = new();
        public List<MonitorAssignment> Monitors { get; set; } = new();

        /// <summary>
        /// Garante grade válida: remove áreas fora da grade ou sobrepostas
        /// e preenche células livres com áreas 1x1.
        /// </summary>
        public void Normalize()
        {
            NormalizeGrid(this, Tiles.Count == 0 ? Dashboards : null);

            foreach (var monitor in Monitors)
            {
                // Migra o formato antigo: um dashboard no monitor inteiro
                if (monitor.Tiles.Count == 0 && !string.IsNullOrEmpty(monitor.Dashboard))
                {
                    monitor.Rows = 1;
                    monitor.Columns = 1;
                    monitor.Tiles.Add(new WallTile { Dashboard = monitor.Dashboard });
                }

                monitor.Dashboard = null;
                NormalizeGrid(monitor, null);
            }
        }

        /// <summary>
        /// Todas as áreas: da grade da parede e das grades dos monitores.
        /// </summary>
        public IEnumerable<WallTile> AllTiles()
        {
            return Tiles.Concat(Monitors.SelectMany(m => m.Tiles));
        }

        /// <summary>
        /// Preenche células livres. Se autoAssign for informado, distribui
        /// esses dashboards ativos pelas células novas.
        /// </summary>
        public static void NormalizeGrid(IGridLayout grid, IList<DashboardConfig>? autoAssign)
        {
            grid.Rows = Math.Clamp(grid.Rows, 1, MaxSize);
            grid.Columns = Math.Clamp(grid.Columns, 1, MaxSize);

            int rows = grid.Rows;
            int columns = grid.Columns;
            var used = new bool[rows, columns];
            var valid = new List<WallTile>();

            foreach (var tile in grid.Tiles)
            {
                if (tile.Row < 0 || tile.Column < 0 ||
                    tile.RowSpan < 1 || tile.ColumnSpan < 1 ||
                    tile.Row + tile.RowSpan > rows ||
                    tile.Column + tile.ColumnSpan > columns)
                    continue;

                if (Cells(tile).Any(c => used[c.r, c.c]))
                    continue;

                foreach (var c in Cells(tile))
                    used[c.r, c.c] = true;

                valid.Add(tile);
            }

            var enabled = autoAssign?.Where(d => d.Enabled).ToList() ?? new();
            int next = 0;

            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < columns; c++)
                {
                    if (used[r, c])
                        continue;

                    valid.Add(new WallTile
                    {
                        Row = r,
                        Column = c,
                        Dashboard = next < enabled.Count
                            ? enabled[next++].Name
                            : string.Empty
                    });
                }
            }

            grid.Tiles = valid
                .OrderBy(t => t.Row)
                .ThenBy(t => t.Column)
                .ToList();
        }

        private static IEnumerable<(int r, int c)> Cells(WallTile t)
        {
            for (int r = t.Row; r < t.Row + t.RowSpan; r++)
                for (int c = t.Column; c < t.Column + t.ColumnSpan; c++)
                    yield return (r, c);
        }
    }

    public static class ConfigService
    {
        private static readonly string FilePath =
            Path.Combine(AppContext.BaseDirectory, "videowallsettings.json");

        private static readonly JsonSerializerOptions Options =
            new() { WriteIndented = true };

        public static VideoWallSettings Load()
        {
            if (!File.Exists(FilePath))
                throw new FileNotFoundException(
                    $"Arquivo de configuração não encontrado: {FilePath}");

            string json = File.ReadAllText(FilePath);

            var settings = JsonSerializer.Deserialize<VideoWallSettings>(json)
                           ?? new VideoWallSettings();

            settings.Normalize();
            return settings;
        }

        public static void Save(VideoWallSettings settings)
        {
            File.WriteAllText(
                FilePath,
                JsonSerializer.Serialize(settings, Options));
        }

        public static VideoWallSettings Clone(VideoWallSettings settings)
        {
            return JsonSerializer.Deserialize<VideoWallSettings>(
                       JsonSerializer.Serialize(settings))
                   ?? new VideoWallSettings();
        }
    }
}
