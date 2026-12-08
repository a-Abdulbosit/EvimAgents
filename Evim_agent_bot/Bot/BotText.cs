namespace Evim_agent_bot.Bot;

/// <summary>Bot messages in Russian and Uzbek (Latin).</summary>
public static class BotText
{
    private static readonly Dictionary<string, (string Ru, string Uz)> Texts = new()
    {
        ["no_access"] = (
            "⛔ У вас нет доступа. Передайте менеджеру ваш Telegram ID: <code>{0}</code>",
            "⛔ Sizda ruxsat yo'q. Menejerga Telegram ID raqamingizni yuboring: <code>{0}</code>"),
        ["welcome"] = (
            "👋 Добро пожаловать, {0}!\n\n🗺️ Карта, маршрут на сегодня и визиты — кнопка «Открыть приложение».\n📍 Чтобы быстро добавить магазин, отправьте <b>локацию</b> (📎 → Локация).\n\n/lang — язык, /cancel — отменить",
            "👋 Xush kelibsiz, {0}!\n\n🗺️ Xarita, bugungi marshrut va tashriflar — «Ilovani ochish» tugmasi.\n📍 Do'konni tez qo'shish uchun <b>lokatsiya</b> yuboring (📎 → Lokatsiya).\n\n/lang — til, /cancel — bekor qilish"),
        ["open_app"] = ("🗺️ Открыть приложение", "🗺️ Ilovani ochish"),
        ["menu_button"] = ("Приложение", "Ilova"),
        ["choose_lang"] = ("Выберите язык:", "Tilni tanlang:"),
        ["lang_set"] = ("✅ Язык: русский", "✅ Til: o'zbekcha"),
        ["cancelled"] = ("❌ Добавление магазина отменено.", "❌ Do'kon qo'shish bekor qilindi."),
        ["nothing_to_cancel"] = ("Нечего отменять.", "Bekor qiladigan narsa yo'q."),
        ["location_received"] = (
            "📍 Локация получена!\nВведите <b>название магазина</b>.\n\n/cancel — отменить",
            "📍 Lokatsiya qabul qilindi!\n<b>Do'kon nomini</b> kiriting.\n\n/cancel — bekor qilish"),
        ["nearby_warning"] = (
            "⚠️ Рядом уже есть: {0}\nЕсли это тот же магазин — нажмите /cancel и отметьте визит в приложении.",
            "⚠️ Yaqinda allaqachon bor: {0}\nAgar bu o'sha do'kon bo'lsa — /cancel bosing va ilovada tashrifni belgilang."),
        ["name_invalid"] = ("Введите название магазина (от 2 до 200 символов).", "Do'kon nomini kiriting (2 dan 200 belgigacha)."),
        ["ask_phone"] = (
            "🔢 Введите <b>номер телефона</b> контакта в магазине, например 901234567.",
            "🔢 Do'kondagi kontaktning <b>telefon raqamini</b> kiriting, masalan 901234567."),
        ["phone_invalid"] = (
            "❗ Неверный номер. Нужно 9 цифр, например 901234567 или +998901234567.",
            "❗ Noto'g'ri raqam. 9 ta raqam kerak, masalan 901234567 yoki +998901234567."),
        ["ask_contact_name"] = (
            "👤 Как зовут контакт (продавец, владелец)? Если не знаете — напишите «нет».",
            "👤 Kontaktning ismi (sotuvchi, egasi)? Bilmasangiz — «yo'q» deb yozing."),
        ["ask_notes"] = (
            "📝 <b>Комментарий</b> о магазине? Если нет — напишите «нет».",
            "📝 Do'kon haqida <b>izoh</b>? Bo'lmasa — «yo'q» deb yozing."),
        ["ask_status"] = ("📌 Выберите <b>статус</b> партнёра:", "📌 Hamkor <b>holatini</b> tanlang:"),
        ["status_hint"] = ("Нажмите одну из кнопок статуса выше.", "Yuqoridagi holat tugmalaridan birini bosing."),
        ["status_0"] = ("🕓 Новый", "🕓 Yangi"),
        ["status_1"] = ("✅ Активный", "✅ Faol"),
        ["status_2"] = ("❌ Неактивный", "❌ Faol emas"),
        ["ask_photo"] = ("📷 Отправьте фото магазина (или напишите «нет»).", "📷 Do'kon rasmini yuboring (yoki «yo'q» deb yozing)."),
        ["save_error"] = (
            "❌ Ошибка при сохранении. Попробуйте ещё раз отправить фото или «нет».",
            "❌ Saqlashda xatolik. Rasmni yoki «yo'q» ni qayta yuboring."),
        ["saved"] = (
            "✅ Сохранено:\n🏪 {0}\n📞 {1}\n📍 {2}\n{3}\n📅 Следующий визит: {4}",
            "✅ Saqlandi:\n🏪 {0}\n📞 {1}\n📍 {2}\n{3}\n📅 Keyingi tashrif: {4}"),
        ["reminder"] = (
            "☀️ Доброе утро! Сегодня по плану визитов: <b>{0}</b>.\nОткройте маршрут в приложении.",
            "☀️ Xayrli tong! Bugun rejadagi tashriflar: <b>{0}</b>.\nMarshrutni ilovada oching."),
    };

    public static string Get(string key, string lang, params object[] args)
    {
        var (ru, uz) = Texts[key];
        var text = lang == "uz" ? uz : ru;
        return args.Length == 0 ? text : string.Format(text, args);
    }

    /// <summary>"нет", "yo'q", "-" and similar mean "skip this question".</summary>
    public static readonly HashSet<string> SkipWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "нет", "net", "yo'q", "yoq", "yo‘q", "йўқ", "йук", "-", ".", "/skip"
    };
}
