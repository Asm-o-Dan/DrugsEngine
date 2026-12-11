using Domain.Entities;
using MediatR;

namespace Application.UseCases.Commands.DrugItemCommands;

/// <summary>
/// Сохранить пачку цен из парсера: препараты, аптеки и цены — несколькими запросами на всю пачку
/// и одной транзакцией. Разобранные парсером объекты не изменяются: при ошибке их можно сохранить повторно.
/// </summary>
public record BulkCreateOrUpdateDrugItemsCommand(IReadOnlyList<DrugItem> Items) : IRequest<BulkSaveResult>;

/// <summary>Итог пакетной записи.</summary>
public record BulkSaveResult(int ItemsCreated, int ItemsUpdated, int DrugsCreated, int StoresCreated, int Skipped);
