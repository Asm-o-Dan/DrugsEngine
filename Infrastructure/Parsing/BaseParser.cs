using HtmlAgilityPack;
using Infrastructure.Configuration;
using Microsoft.Extensions.Options;
using RestSharp;

namespace Infrastructure.Parsing;

/// <summary>Общая загрузка страниц для парсеров: пауза между запросами и ограниченное число повторов.</summary>
public class BaseParser(ILogger<BaseParser> logger, IOptions<ParsingOptions> options)
{
    private readonly RestClient _client = new(new RestClientOptions
    {
        Timeout = TimeSpan.FromSeconds(30),
        UserAgent = options.Value.UserAgent,
    });

    protected ParsingOptions Options => options.Value;

    /// <summary>Пауза перед каждым запросом; сеть может задать свою.</summary>
    protected virtual TimeSpan RequestDelay => options.Value.RequestDelay;

    /// <summary>
    /// Загружает страницу. Возвращает null, если все попытки неудачны.
    /// Ошибки клиента (4xx) не повторяются: страница отсутствует или доступ запрещён.
    /// </summary>
    protected async Task<RestResponse?> FetchPageContent(string url, CancellationToken cancellationToken = default)
    {
        var maxRetries = Math.Max(1, options.Value.MaxRetries);
        for (var attempt = 1; attempt <= maxRetries; attempt++)
        {
            await Task.Delay(RequestDelay, cancellationToken);
            try
            {
                var response = await _client.ExecuteAsync(new RestRequest(url), cancellationToken);
                if (response.IsSuccessful)
                    return response;

                var status = (int)response.StatusCode;
                if (status is >= 400 and < 500)
                {
                    logger.LogWarning("Клиентская ошибка при загрузке {Url}: HTTP {Status}. Повтор не нужен.", url, status);
                    return null;
                }

                logger.LogWarning("Не удалось загрузить {Url} (попытка {Attempt}/{Max}): {Status} {Error}",
                    url, attempt, maxRetries, status, response.ErrorMessage);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Исключение при загрузке {Url} (попытка {Attempt}/{Max})", url, attempt, maxRetries);
            }

            if (attempt < maxRetries)
                await Task.Delay(TimeSpan.FromSeconds(5 * attempt), cancellationToken);
        }

        logger.LogError("Страница {Url} недоступна после {Max} попыток", url, maxRetries);
        return null;
    }

    protected async Task<HtmlDocument?> FetchHtmlDocument(string url, CancellationToken cancellationToken = default)
    {
        var response = await FetchPageContent(url, cancellationToken);
        if (response?.Content is null) return null;
        var doc = new HtmlDocument();
        doc.LoadHtml(response.Content);
        return doc;
    }
}
