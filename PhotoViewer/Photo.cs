using System.Text.Encodings.Web; // настройка кодировки, чтобы русские буквы в JSON писались нормально
using System.Text.Json; // стандартные инструменты сериализации и десериализации JSON
using System.Text.Json.Serialization; // атрибут [JsonIgnore] для пропуска лишних свойств в JSON

namespace PhotoViewer;

// цвет пикселя в формате RGB; struct (значимый тип) — хранит 3 байта без лишней нагрузки на память
public struct Pixel
{
    // каналы цвета: byte хранит строго числа от 0 до 255
    public byte R { get; set; }
    public byte G { get; set; }
    public byte B { get; set; }

    // конструктор для создания цвета в одну строку
    public Pixel(byte r, byte g, byte b)
    {
        R = r;
        G = g;
        B = b;
    }

    // готовые заготовки чёрного и белого цветов
    public static Pixel Black => new Pixel(0, 0, 0);
    public static Pixel White => new Pixel(255, 255, 255);

    // создаёт Pixel из int с обрезкой в [0..255] через Math.Clamp (защита от переполнения после фильтров)
    public static Pixel FromRgb(int r, int g, int b)
    {
        byte cr = (byte)Math.Clamp(r, 0, 255);
        byte cg = (byte)Math.Clamp(g, 0, 255);
        byte cb = (byte)Math.Clamp(b, 0, 255);
        return new Pixel(cr, cg, cb);
    }

    // переводит цвет в читаемый вид для истории Changes и консоли
    public override string ToString() => $"RGB({R}, {G}, {B})";
}

// одна изменённая точка на фото; class (ссылочный тип), чтобы менять координаты прямо в циклах
public class PixelPoint
{
    public int X { get; set; }
    public int Y { get; set; }
    public Pixel Color { get; set; }

    // пустой конструктор нужен System.Text.Json при загрузке из JSON
    public PixelPoint() { }

    // конструктор для удобного создания точки в коде
    public PixelPoint(int x, int y, Pixel color)
    {
        X = x;
        Y = y;
        Color = color;
    }
}

// текстовая надпись на фотографии
public class TextLabel
{
    public string Text { get; set; } = ""; // пустая строка по умолчанию защищает от null
    public int X { get; set; }
    public int Y { get; set; }
    public Pixel Color { get; set; }

    // пустой конструктор нужен для загрузки из JSON
    public TextLabel() { }

    // основной конструктор для создания надписи
    public TextLabel(string text, int x, int y, Pixel color)
    {
        Text = text;
        X = x;
        Y = y;
        Color = color;
    }
}

// элемент коллажа: запоминает путь и расположение вставленного фото
public class CollageItem
{
    public string PhotoPath { get; set; } = "";
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    // пустой конструктор нужен для загрузки из JSON
    public CollageItem() { }

    // основной конструктор для добавления элемента коллажа
    public CollageItem(string photoPath, int x, int y, int width, int height)
    {
        PhotoPath = photoPath;
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }
}

// модель фотографии: разреженное хранение (фон BaseColor + списки правок вместо тяжёлой матрицы)
public class Photo
{
    // общие настройки JSON: отступы (WriteIndented) и читаемая кириллица без экранирования
    public static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // основные характеристики фото: путь к файлу, размеры и цвет фона по умолчанию
    public string FilePath { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public Pixel BaseColor { get; set; } = Pixel.Black;

    // списки правок: изменённые пиксели, надписи, части коллажа, текстовый лог и снимки для Undo
    public List<PixelPoint> ModifiedPixels { get; set; } = new List<PixelPoint>();
    public List<TextLabel> Labels { get; set; } = new List<TextLabel>();
    public List<CollageItem> CollageItems { get; set; } = new List<CollageItem>();
    public List<string> Changes { get; set; } = new List<string>();
    public List<Photo> History { get; set; } = new List<Photo>();

    // список разрешённых расширений файлов изображений
    private static readonly string[] AllowedExtensions = { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".webp" };

    // проверяет, что путь не пустой и оканчивается на разрешённое расширение изображения
    public static void ValidateFilePath(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Путь к файлу не может быть пустым.");

        // переводим расширение в нижний регистр, чтобы .JPG и .jpg обрабатывались одинаково
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (Array.IndexOf(AllowedExtensions, ext) < 0) // -1 означает, что расширение не найдено в списке
            throw new ArgumentException("Путь должен указывать на файл изображения (.jpg, .jpeg, .png, .bmp, .gif, .webp).");
    }

    // открывает существующий файл изображения с диска (проверяет ещё и File.Exists)
    public static Photo Open(string filePath)
    {
        ValidateFilePath(filePath);
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"Файл '{filePath}' не найден.");

        return new Photo(filePath);
    }

    // пустой конструктор нужен для загрузки из JSON и создания копии в SaveStateForUndo
    public Photo() { }

    // конструктор с параметрами по умолчанию; не проверяет File.Exists (нужен для коллажей и тестов)
    public Photo(string filePath, int width = 800, int height = 600, Pixel? fill = null)
    {
        ValidateFilePath(filePath);
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Размеры должны быть положительными.");

        FilePath = filePath;
        Width = width;
        Height = height;
        BaseColor = fill ?? Pixel.Black; // если fill не передали (null), берём чёрный цвет
    }

    // проверяет попадание координат в границы фото (0..Width-1 и 0..Height-1)
    public bool IsInBounds(int x, int y)
    {
        return x >= 0 && x < Width && y >= 0 && y < Height;
    }

    // проверяет границы и бросает исключение при неверных координатах
    public void EnsureInBounds(int x, int y)
    {
        if (!IsInBounds(x, y))
            throw new ArgumentOutOfRangeException($"Координаты ({x}, {y}) вне границ {Width}x{Height}.");
    }

    // индексатор photo[x, y]; [JsonIgnore] запрещает сериализатору сохранять его отдельно
    [JsonIgnore]
    public Pixel this[int x, int y]
    {
        get
        {
            EnsureInBounds(x, y);
            // ищем последнюю правку точки (x, y) с конца; если её не красили, возвращаем фон BaseColor
            for (int i = ModifiedPixels.Count - 1; i >= 0; i--)
            {
                if (ModifiedPixels[i].X == x && ModifiedPixels[i].Y == y)
                    return ModifiedPixels[i].Color;
            }
            return BaseColor;
        }
        set
        {
            EnsureInBounds(x, y);
            // удаляем старую запись с теми же (x, y); идём с конца (i--), чтобы RemoveAt не сбивал индексы
            for (int i = ModifiedPixels.Count - 1; i >= 0; i--)
            {
                if (ModifiedPixels[i].X == x && ModifiedPixels[i].Y == y)
                    ModifiedPixels.RemoveAt(i);
            }
            ModifiedPixels.Add(new PixelPoint(x, y, value));
        }
    }

    // паттерн Снимок: сохраняет глубокую копию текущего состояния в History перед изменением
    public void SaveStateForUndo()
    {
        var copy = new Photo
        {
            FilePath = FilePath,
            Width = Width,
            Height = Height,
            BaseColor = BaseColor
        };

        // копируем элементы в циклах заново, чтобы будущие правки не портили сохранённый снимок; copy.History остаётся пустым
        foreach (var p in ModifiedPixels)
            copy.ModifiedPixels.Add(new PixelPoint(p.X, p.Y, p.Color));
        foreach (var l in Labels)
            copy.Labels.Add(new TextLabel(l.Text, l.X, l.Y, l.Color));
        foreach (var c in CollageItems)
            copy.CollageItems.Add(new CollageItem(c.PhotoPath, c.X, c.Y, c.Width, c.Height));
        foreach (var ch in Changes)
            copy.Changes.Add(ch);

        History.Add(copy);
    }

    // переводит текущую фотографию в JSON-строку
    public string ToJson()
    {
        return JsonSerializer.Serialize(this, JsonOptions);
    }

    // восстанавливает объект Photo из JSON-строки; ?? throw защищает от результата null
    public static Photo FromJson(string json)
    {
        return JsonSerializer.Deserialize<Photo>(json)
            ?? throw new InvalidOperationException("Не удалось загрузить фото из JSON.");
    }
}
