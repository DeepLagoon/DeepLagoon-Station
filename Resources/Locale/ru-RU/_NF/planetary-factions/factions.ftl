# Planetary Factions Localization (Russian)

# Faction Names
planetary-faction-colonial-marines = Колониальные морпехи
planetary-faction-syndicate-cell = Синдикаторская ячейка
planetary-faction-free-traders = Свободные торговцы
planetary-faction-cult-of-the-red-planet = Культ Красной Планеты
planetary-faction-omega-legion = Омега-Легион

planetary-faction-colonial-marines-desc = Дисциплинированная сила колонизаторов, специализирующаяся на обороне и удержании территорий.
planetary-faction-syndicate-cell-desc = Коверная и технологично перевооружённая группировка, использующая саботаж и внезапные удары.
planetary-faction-free-traders-desc = Нейтральные купцы, чья главная сила — логистика и экономическое влияние.
planetary-faction-cult-of-the-red-planet-desc = Фанатичная группировка, поклоняющаяся древней технологиям. Использует нестандартное вооружение.
planetary-faction-omega-legion-desc = Максимальный уровень угрозы. Элитные бои с передовым вооружением и тактикой.

# Planet Threat Levels
planet-threat-level-peaceful1 = Мирная (1)
planet-threat-level-peaceful2 = Мирная (2)
planet-threat-level-frontier3 = Фронтир (3)
planet-threat-level-frontier4 = Фронтир (4)
planet-threat-level-frontier5 = Фронтир (5)
planet-threat-level-warzone6 = Зона войны (6)
planet-threat-level-warzone7 = Зона войны (7)
planet-threat-level-warzone8 = Зона войны (8)
planet-threat-level-blacksite9 = Чёрный объект (9)
planet-threat-level-omega10 = Омега (10)

planet-threat-level-peaceful1-desc = Спокойная планета без заметной фракционной активности.
planet-threat-level-peaceful2-desc = Малая фракционная активность, редкие патрули.
planet-threat-level-frontier3-desc = Умеренная активность. Появление баз и конвоев.
planet-threat-level-frontier4-desc = Активные фракции с укреплёнными базами.
planet-threat-level-frontier5-desc = Контролируемые территории, ЗРК активны.
planet-threat-level-warzone6-desc = Активные боевые действия. Частые стычки.
planet-threat-level-warzone7-desc = Жёсткие бои. Тяжёлая техника на поле.
planet-threat-level-warzone8-desc = Всеобщая мобилизация. Только один такой мир за раунд.
planet-threat-level-blacksite9-desc = Секретный объект. Экстремальный уровень угрозы.
planet-threat-level-omega10-desc = ОМЕГА-ПРОТОКОЛ. Абсолютная угроза. Только один за раунд.

# Admin Commands
cmd-setplanetthreat = Установить уровень угрозы планеты: setplanetthreat <mapId> <1-10>
cmd-setplanetthreat-usage = Использование: setplanetthreat <mapId> <level 1-10>
cmd-setplanetthreat-invalid = Неверные аргументы. Использование: setplanetthreat <mapId> <level 1-10>
cmd-setplanetthreat-success = Уровень угрозы планеты {0} установлен на {1} ({2}). Охота={3}.
cmd-setplanetthreat-error-map = Карта {0} не существует.
cmd-setplanetthreat-error-nodirector = На карте {0} нет компонента PlanetDirector.
cmd-setplanetthreat-error-high = Нельзя установить угрозу 8+: другая планета с угрозой 8+ уже существует в этом раунде.

cmd-spawnplanetfactions = Создать тестовую планету с фракционными базами: spawnplanetfactions [уровень]
cmd-spawnplanetfactions-usage = Использование: spawnplanetfactions [уровень 1-10]
cmd-spawnplanetfactions-error-high = Нельзя создать угрозу 8+: другая планета с высокой угрозой уже существует.
cmd-spawnplanetfactions-success = Планета для битв карта {0} создана с угрозой {1}. Используйте 'map {0}' или телепорт.

# Faction Economy
faction-economy-resource-ore = Руда
faction-economy-resource-steel = Сталь
faction-economy-resource-plasma = Плазма
faction-economy-resource-food = Еда
faction-economy-resource-medicine = Медикаменты

# Construction
construction-phase-blueprint = Черновик
construction-phase-scaffold = Помост
construction-phase-completed = Завершён
construction-phase-damaged = Повреждён

# Checkpoint
checkpoint-access-denied = "Доступ запрещён. Вы не являетесь членом фракции {0}."
checkpoint-guest-pass-issued = "Вам выдан временный пропуск для фракции {0}. Действует {1} минут."
checkpoint-guest-pass-expired = "Ваш пропуск истёк."
checkpoint-contraband-detected = "Обнаружен контрабандный предмет! {0}"
checkpoint-property-theft = "Кража фракционного имущества зафиксирована! {0}"
checkpoint-sabotage = "Саботаж обнаружен! {0}"

# Radio
radio-alert-hq = "ШТАБ: {0}"
radio-warning-shuttle = "ВНИМАНИЕ: Несанкционированный шаттл в зоне ответственности {0}. Покините сектор немедленно."
radio-warning-shot = "ПРЕДУПРЕДИТЕЛЬНЫЙ ВЫСТРЕЛ: Вы нарушаете воздушное пространство фракции {0}. Следующий будет боеприпасом."

# Chatter / Chat
planetary-factions-aa-warning = "ВНИМАНИЕ: Несанкционированный шаттл в зоне ПВО! Покидайте сектор немедленно!"

# Building Types
building-type-headquarters = Штаб-квартира
building-type-warehouse = Склад
building-type-barracks = Казармы
building-type-powerplant = Электростанция
building-type-medbay = Лазарет
building-type-garage = Гараж
building-type-ruinedblock = Руины

# Squad Orders
squad-order-idle = Бездействие
squad-order-move = Движение
squad-order-assault = Штурм
squad-order-defend = Оборона
squad-order-ambush = Засада
squad-order-retreat = Отступление
squad-order-escort = Сопровождение
squad-order-search-and-destroy = Разведка и уничтожение

# Civilian Roles
civilian-role-miner = Шахтёр
civilian-role-engineer = Инженер
civilian-role-merchant = Торговец
civilian-role-medic = Медик

# AI Vehicle States
ai-vehicle-idle = Ожидание
ai-vehicle-moving-to-rally = Движение к точке сбора
ai-vehicle-moving-to-dropoff = Движение к точке высадки
ai-vehicle-deploying-troops = Высадка войск
ai-vehicle-fire-support = Огневая поддержка
ai-vehicle-returning-to-base = Возврат на базу
ai-vehicle-evacuating = Эвакуация
ai-vehicle-disabled = Выведен из строя

# Hq Adaptation Doctrines
hq-adaptation-anti-sniper = Противоснайперская
hq-adaptation-breacher = Штурмовая
hq-adaptation-recon = Разведывательная
hq-adaptation-anti-armor = Противотанковая

# Console output
planet-threat-weighted = "Назначен взвешенный уровень угрозы: {0} (вес: {1})"
planet-threat-max-high = "Достигнут максимум высоких угроз. Переброс..."
faction-base-generated = "Сгенерирована база фракции {0} уровня {1} на карте {2}"
omega-spawn-blocked = "Спавн Омега заблокирован: уже существует планета с высокой угрозой"