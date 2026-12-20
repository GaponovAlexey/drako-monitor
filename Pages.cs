using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Row=System.Collections.Generic.Dictionary<string,object>;
using static Stats;

partial class MonitorWindow {
    Row latestRow;
    Row d=>archive!=null && archive.Count>0?archive.Last():latestRow;
    List<Row> archive;
    readonly List<Row> history=new List<Row>();
    double N(string k)=>d.N(k);
    string V(string k,string unit="",string fmt="N0")=>Num(N(k),unit,fmt);
    string F(string k)=>V(k,"","N2");
    string B(string k)=>Size(N(k));
    static string BytesRate(double n)=>Size(n,"/с");
    static string Rate(double n)=>Num(n,"/с","0.##");
    static string Percent(double n)=>Num(n," %","0.#");
    static string Count(double n)=>Num(n,"","0.#");
    static string State(string s){
        switch(s){
            case "running": case "active": return "Работает";
            case "success":return "Успешно";
            case "exited":case "inactive":return "Остановлен";
            case "restarting":return "Перезапуск";
            case "failed":return "Ошибка";
            case "":return "—";
            default:return s;
        }
    }
    UIElement Capacity()=>Columns(4,
        Gauge("Процессор",Percent(N("cpu")),Blue,N("cpu"),"Логических ядер",V("cores"),"Нагрузка, 1 мин",F("load1"),"Ожидание диска",Percent(N("cpuWait"))),
        Gauge("Память",Percent(N("ramPct")),Violet,N("ramPct"),"Всего",B("ram"),"Занято",B("busyRam"),"Доступно",B("avail")),
        Gauge("Системный диск",Percent(N("diskPct")),Teal,N("diskPct"),"Всего",B("disk"),"Занято",B("diskUsed"),"Доступно",B("diskFree")),
        Gauge("База PostgreSQL",B("dbSize"),Blue,N("connPct"),"Таблиц",V("tablesN"),"Сеансы / макс.",V("clusterClients")+" / "+V("limit"),"Активны в базе",V("active")));
    Border Cpu()=>Plot("Процессор   ·   ядер  "+V("cores"),"cpu","Занято",Blue,Percent,"cpuWait","Ожидание диска",Amber,100);
    Border Network()=>Plot("Сеть","rxRate","Вход",Teal,BytesRate,"txRate","Выход",Violet);
    Border Traffic()=>Plot("Диск","rdRate","Чтение",Blue,BytesRate,"wrRate","Запись",Amber);
    Border Connections()=>Plot("Подключения к базе","clients","Всего",Violet,Count,"active","Активные",Teal);
    Border Transactions()=>Plot("Транзакции","commitsRate","Принято",Blue,Rate,"rollsRate","Откаты",Amber);
    Border Memory()=>Plot("Память   ·   "+B("busyRam")+" из "+B("ram"),"ramPct","Занято",Violet,Percent,cap:100);
    UIElement Overview(){
        return Stack(Capacity(),
            Columns(2,Cpu(),Network(),Traffic(),Transactions()),
            Columns(3,Facts("Сервер","Без перезагрузки",Duration(N("up")),"Дисковых операций",Rate(N("opsRate")),"Веб-сервер",State(d.S("nginx"))),
            Facts("PostgreSQL","Попадания в кэш",Percent(N("cache")),"Ждут блокировку",V("waiting"),"Откаты",Rate(N("rollsRate"))),
            Facts("Веб-запросы","Запросов",Rate(N("rps")),"Ошибки 4xx / 5xx",V("bad")+" / "+V("error"),"Сбор показателей",V("took"," мс"))));
    }
    UIElement Server()=>Stack(Capacity(),Columns(2,Cpu(),Memory(),Network(),Traffic()),
        Columns(3,
        Facts("Процессор","Ядер",V("cores"),"Нагрузка за 1 мин",F("load1"),"За 5 / 15 мин",F("load5")+" / "+F("load15"),
        "Время у гипервизора",Percent(N("steal")),"Потоков",V("tasks"),"Время работы",Duration(N("up"))),
        Facts("Память и сеть","Всего",B("ram"),"Занято",B("busyRam"),"Доступно",B("avail"),"Подкачка",B("swapUsed")+" / "+B("swap"),
        "Получено",B("rx"),"Отправлено",B("tx"),"Потеряно пакетов",V("drops")),
        Facts("Системный диск","Всего",B("disk"),"Резерв системы",Size(Math.Max(0,N("disk")-N("diskUsed")-N("diskFree"))),"Занято",B("diskUsed"),"Доступно",B("diskFree"),"Загрузка",Percent(N("ioBusy")),
        "Операций",Rate(N("opsRate")),"Записано",B("wr"))),
        Table("Нагрузка по процессам","Программы с одинаковым именем объединены. 100 % соответствует одному ядру. Память показана для самого крупного процесса группы.",
        new[]{"Процесс","Кол-во","Процессор","Память"},new double[]{3,1,1.2,1.3},
        d.Rows("processes").Select(x=>new[]{x.S("name"),x.S("count"),Percent(x.N("cpu")),Size(x.N("mem"))})));
    UIElement Database()=>Stack(Columns(4,
        Metric("Размер базы",B("dbSize"),V("tablesN")+" таблиц",Blue),
        Metric("Кэш PostgreSQL",Percent(N("cache")),"За всё время статистики",Teal),
        Metric("Сеансы кластера",V("clusterClients")+" / "+V("limit"),"Без самого монитора",Violet),
        Metric("Транзакции",Rate(N("tps")),"Включая мониторинг",Blue)),
        Columns(2,Connections(),Transactions(),Plot("Изменённые строки","writeRows","Всего",Violet,Rate,"deletedRate","Удалено",Amber),
        Plot("Журнал и временные файлы","walRate","WAL",Teal,BytesRate,"tempRate","Временные",Amber)),
        Columns(3,Facts("Сеансы базы","В ожидании",V("idle"),"Простой в транзакции",V("idleTx"),"Ждут блокировку",V("waiting"),
        "Старейшая транзакция",Duration(N("oldest")),"Долгий запрос",Duration(N("longest")),"Взаимоблокировки",V("deadlocks"),"Прерваны сеансы",V("sessionsLost")),
        Facts("Чтение и запись","Получено строк",Rate(N("returnedRate")),"Извлечено строк",Rate(N("fetchedRate")),
        "Добавлено",Rate(N("insertedRate")),"Обновлено",Rate(N("updatedRate")),"Прочитано блоков",Rate(N("readsRate")),"Блоков из кэша",Rate(N("hitsRate")),"Временные файлы",V("files")),
        Facts("Кластер PostgreSQL","Версия",double.IsNaN(N("pgVersion"))?"—":Num(Math.Floor(N("pgVersion")/10000))+"."+Num(N("pgVersion")%10000),"Время работы",Duration(N("pgUp")),
        "Контрольные точки",V("checkpoints"),"Из них внеплановых",V("forced"),"Очисток сейчас",V("vacuum"),"Ждут блокировку",V("locks"),"Реплики",V("replicas"))));
    UIElement Tables(){
        var labels=new[]{"Таблица","Всего","Индексы","Строк","Устарело","Обходы","По индексу","Очистка"};
        return Stack(Columns(3,Metric("Таблицы",V("tablesN"),"Пользовательские схемы",Blue),
            Metric("Живые строки",V("live"),"Оценка PostgreSQL",Teal),Metric("Устаревшие версии",V("dead"),"Ожидают очистки",Violet)),
            Table("Крупные таблицы","До 15 из 40 крупнейших по оценке страниц. Размер включает индексы. Последний столбец показывает, как давно была очистка.",
            labels,new double[]{2.9,1.25,1.25,1.1,1.1,1.05,1.25,1.2},
            d.Rows("tables").Select(x=>new[]{x.S("name"),Size(x.N("bytes")),Size(x.N("idx")),Num(x.N("live")),Num(x.N("dead")),Num(x.N("scans")),Num(x.N("indexes")),Duration(x.N("age"))})),
            Table("Очередь очистки","Больше всего устаревших версий строк. Статистика обновляется раз в две минуты.",
            new[]{"Таблица","Живые","Устаревшие","Последняя очистка"},new double[]{4,1.3,1.3,2},
            d.Rows("cleanup").Select(x=>new[]{x.S("name"),Num(x.N("live")),Num(x.N("dead")),Duration(x.N("age"))})));
    }
    UIElement Queries()=>Stack(Columns(3,
        Metric("Варианты запросов",V("qcount"),"За "+Duration(N("qAge")),Violet),
        Metric("Вызовы",V("calls"),"По накопленной статистике",Blue),
        Metric("Среднее время",Num(N("execMs")/N("calls")," мс","N2"),"Только время выполнения",Teal)),
        Table("Запросы с наибольшим общим временем","Обновление раз в минуту. Для защиты данных видны только номера запросов. Время указано в миллисекундах.",
        new[]{"Номер запроса","Вызовы","Всего, мс","Среднее, мс","Пик, мс","Строки"},new double[]{2.2,1.1,1.4,1.2,1.2,1.2},
        d.Rows("queries").Select(x=>new[]{x.S("id"),Num(x.N("calls")),Num(x.N("ms")),Num(x.N("avg"),"","N2"),Num(x.N("peak"),"","N1"),Num(x.N("rows"))})));
    UIElement Services(){
        var containers=d.Rows("containers").OrderByDescending(x=>x.S("status")=="running").ThenByDescending(x=>x.N("mem")).ToList();
        return Stack(Columns(3,Facts("Службы","Nginx",State(d.S("nginx")),"PostgreSQL",State(d.S("postgres")),"Контейнеров запущено",d.ContainsKey("containers")?containers.Count(x=>x.S("status")=="running").ToString():"—"),
            Facts("Резервные копии","Таймер",State(d.S("backup")),"Результат службы",State(d.S("backupResult")),"Возраст архива WAL",Duration(N("archiveAge"))),
            Facts("За последний интервал","Запросы Nginx",V("http"),"Ошибки 4xx",V("bad"),"Ошибки 5xx",V("error"))),
            Table("Контейнеры","100 % процессора соответствует одному ядру. Память включает кэш. Остановленные контейнеры могут относиться к прошлым версиям.",
            new[]{"Имя","Состояние","Процессор","Память","Перезапуски"},new double[]{3.6,1.5,1.1,1.25,1.25},containers.Select(x=>new[]{x.S("name"),State(x.S("status")),Percent(x.N("cpu")),Size(x.N("mem")),x.S("restarts")})));
    }
}
