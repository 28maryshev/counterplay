using System.Net.Http;
using System.Net.Sockets;

namespace Counterplay;

/// <summary>
/// Чем кончилась отправка в клиент Лиги: руны, предметы, заклинания, слоты.
/// Причины разные — и игроку говорим разное: нажать ещё раз, запустить клиент
/// или поправить страницу (<see cref="SentText"/>).
/// </summary>
public enum Sent
{
    Ok,

    /// Клиент не запущен: отправлять некуда.
    NoClient,

    /// Запущен, но не ответил — или ответил не то.
    NoAnswer,

    /// Ответил отказом.
    Refused,

    /// Пока окно было открыто, страницы в клиенте поменяли: не писали ничего.
    Changed,

    /// Мест для страниц в клиенте не осталось: новая не встала.
    SlotsFull,

    /// Странице игрока, уступающей слот, некуда уйти: в клиенте всё как было.
    ReserveFull,

    /// Клиент не отдал список наборов предметов: не писали ничего.
    SetsUnread,
}

public static class SentText
{
    /// По коду ответа клиента.
    public static Sent Of(int status) =>
        ClientActionStats.Succeeded(status) ? Sent.Ok : status <= 0 ? Sent.NoAnswer : Sent.Refused;

    /// По сорвавшемуся запросу: порт закрыт — клиента нет.
    public static Sent Of(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is SocketException { SocketErrorCode: SocketError.ConnectionRefused }) return Sent.NoClient;
        return Sent.NoAnswer;
    }

    /// Что сказать игроку, если не вышло. <paramref name="refused"/> — слова про отказ: у
    /// рун, предметов и заклинаний он свой.
    public static string Say(this Sent sent, string refused = "own.refused") => Loc.T(sent switch
    {
        Sent.NoClient => "own.noClient",
        Sent.Refused => refused,
        Sent.Changed => "own.changed",
        Sent.SlotsFull => "own.slotsFull",
        Sent.ReserveFull => "own.fullApply",
        Sent.SetsUnread => "own.setsUnread",
        _ => "own.noAnswer",
    });
}
