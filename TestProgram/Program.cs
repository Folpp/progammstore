using System.Text;

// Parent process reads redirected output as UTF-8; set it explicitly for Cyrillic text.
Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

Console.WriteLine("ProgramHub: тестовая программа запущена.");
Console.WriteLine($"Время запуска: {DateTime.Now:HH:mm:ss}");
Console.WriteLine("Остановите её через раздел «Процессы» в ProgramHub.");

// Остаёмся запущенными, чтобы проверить отображение процесса и его остановку.
await Task.Delay(Timeout.Infinite);
