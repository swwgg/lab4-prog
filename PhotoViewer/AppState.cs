using System.Text.Json;

namespace PhotoViewer;

// состояние приложения: хранит все открытые фотографии и индекс текущей выбранной фотографии
public class AppState
{
    public List<Photo> Photos { get; set; } = new List<Photo>();
    public int CurrentIndex { get; set; }

    // возвращает активное фото или null, если список пуст; Math.Clamp страхует индекс от выхода за границы
    public Photo? GetCurrentPhoto()
    {
        if (Photos.Count == 0)
            return null;

        CurrentIndex = Math.Clamp(CurrentIndex, 0, Photos.Count - 1);
        return Photos[CurrentIndex];
    }

    // закрывает активное фото и корректирует CurrentIndex, если удалили последний элемент списка
    public void CloseCurrentPhoto()
    {
        if (Photos.Count == 0)
            throw new InvalidOperationException("Нет открытых фотографий для закрытия.");

        CurrentIndex = Math.Clamp(CurrentIndex, 0, Photos.Count - 1);
        Photos.RemoveAt(CurrentIndex);

        if (Photos.Count == 0)
            CurrentIndex = 0;
        else if (CurrentIndex >= Photos.Count)
            CurrentIndex = Photos.Count - 1;
    }

    // сериализует всё состояние (список фото, их правки и историю) в JSON-строку с общими настройками
    public string ToJson()
    {
        return JsonSerializer.Serialize(this, Photo.JsonOptions);
    }

    // восстанавливает AppState из JSON-строки; при null возвращает пустую сессию
    public static AppState FromJson(string json)
    {
        return JsonSerializer.Deserialize<AppState>(json) ?? new AppState();
    }

    // записывает JSON состояния в файл на диске
    public void SaveToFile(string filePath)
    {
        File.WriteAllText(filePath, ToJson());
    }

    // загружает состояние с диска; при первом запуске без файла возвращает пустой AppState
    public static AppState LoadFromFile(string filePath)
    {
        if (!File.Exists(filePath))
            return new AppState();

        string json = File.ReadAllText(filePath);
        return FromJson(json);
    }
}
