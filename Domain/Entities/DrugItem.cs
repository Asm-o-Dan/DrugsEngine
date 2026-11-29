using Domain.DomainEvents;
using Domain.Validators;
using FluentValidation;
using FluentValidation.Results;

namespace Domain.Entities;

/// <summary>
/// Промежуточная сущность для связи Drug и DrugStore
/// </summary>
public class DrugItem : BaseEntity<DrugItem>
{
    /// <summary>
    /// Конструктор сущности DrugItem с внешними ключами и опциональными навигационными свойствами
    /// </summary>
    /// <param name="drugId">Внешний ключ для Drug</param>
    /// <param name="drugStoreId">Внешний ключ для DrugStore</param>
    /// <param name="count">Количество лекарства в магазине</param>
    /// <param name="cost">Стоимость лекарства в магазине</param>
    /// <param name="drug">Объект типа Drug, связанный с DrugItem</param>
    /// <param name="drugStore">Объект типа DrugStore, связанный с DrugItem</param>
    /// <exception cref="ValidationException">Выбрасывается, если валидация не пройдена</exception>
    /// <param name="priceUpdatedAt">Когда цену обновил источник (UTC); null — неизвестно, берётся текущее время</param>
    /// <param name="stockLevel">Уровень остатка, если источник его сообщает</param>
    public DrugItem(Guid drugId, Guid drugStoreId, double count, decimal cost, Drug? drug = null, DrugStore? drugStore = null,
        DateTime? priceUpdatedAt = null, StockLevel? stockLevel = null)
    {
        DrugId = drug != null && drug.Id != Guid.Empty ? drug.Id : drugId;
        DrugStoreId = drugStore != null && drugStore.Id != Guid.Empty ? drugStore.Id : drugStoreId;
        StockLevel = stockLevel;
        Count = count;
        Cost = cost;
        Drug = drug;
        DrugStore = drugStore;
        SeenAt = DateTime.UtcNow;
        ReportedPriceUpdatedAt = priceUpdatedAt;
        UpdatedAt = priceUpdatedAt ?? SeenAt;
        ValidateEntity(new DrugItemValidator());
    }

    /// <summary>
    /// Конструктор сущности DrugItem с навигационными объектами
    /// </summary>
    /// <param name="count">Количество лекарства в магазине</param>
    /// <param name="cost">Стоимость лекарства в магазине</param>
    /// <param name="drug">Объект типа Drug, связанный с DrugItem</param>
    /// <param name="drugStore">Объект типа DrugStore, связанный с DrugItem</param>
    /// <exception cref="ValidationException">Выбрасывается, если валидация не пройдена</exception>
    /// <param name="priceUpdatedAt">Когда цену обновил источник (UTC); null — неизвестно</param>
    /// <param name="stockLevel">Уровень остатка, если источник его сообщает</param>
    public DrugItem(double count, decimal cost, Drug? drug = null, DrugStore? drugStore = null,
        DateTime? priceUpdatedAt = null, StockLevel? stockLevel = null)
        : this(drug?.Id ?? Guid.Empty, drugStore?.Id ?? Guid.Empty, count, cost, drug, drugStore, priceUpdatedAt, stockLevel)
    {
    }

    public DrugItem() { }

    /// <summary>
    /// Внешний ключ для Drug
    /// </summary>
    public Guid DrugId { get; set; }

    /// <summary>
    /// Внешний ключ для DrugStore
    /// </summary>
    public Guid DrugStoreId { get; set; }

    /// <summary>
    /// Количество лекарства в магазине
    /// </summary>
    public double Count { get; set; }

    /// <summary>
    /// Стоимость лекарства в магазине 
    /// </summary>
    public decimal Cost { get; set; }

    /// <summary>
    /// Когда цену обновил источник (UTC) — показывается пользователю как «цена обновлена»
    /// </summary>
    public DateTime UpdatedAt { get; private set; }

    /// <summary>
    /// Дата цены, сообщённая источником (только у разобранных парсером объектов, в БД не хранится).
    /// null — источник дату не сообщает: тогда дата цены меняется, только когда меняется сама цена.
    /// </summary>
    public DateTime? ReportedPriceUpdatedAt { get; private set; }

    /// <summary>
    /// Уровень остатка, если источник его сообщает (у сети «Доктор» — нет)
    /// </summary>
    public StockLevel? StockLevel { get; private set; }

    /// <summary>
    /// Когда парсер последний раз видел это предложение (UTC). Давно не виденные предложения не показываются.
    /// </summary>
    public DateTime SeenAt { get; private set; }

    /// <summary>
    /// Навигационное свойство для связи Drug и DrugItem
    /// </summary>
    public Drug? Drug { get; set; }

    /// <summary>
    /// Навигационное свойство для связи DrugStore и DrugItem
    /// </summary>
    public DrugStore? DrugStore { get; set; }
 

    public void UpdateDrugCountAndCost(double count, decimal cost, DateTime? priceUpdatedAt = null,
        StockLevel? stockLevel = null)
    {
        StockLevel = stockLevel;
        var changed = Count != count || Cost != cost;
        Count = count;
        Cost = cost;
        SeenAt = DateTime.UtcNow;
        if (priceUpdatedAt is not null) UpdatedAt = priceUpdatedAt.Value;
        else if (changed) UpdatedAt = SeenAt;
        ValidateEntity(new DrugItemValidator());
        if (changed)
            AddDomainEvent(new DrugItemUpdatedEvent());
    }
}
