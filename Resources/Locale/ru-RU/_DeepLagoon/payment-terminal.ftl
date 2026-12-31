ent-PaymentTerminal = личный платёжный терминал
    .desc = Привязывается к персонажу проведением ID-карты. Принимает спессо, криптовалюту и LC. Загрузите чистые листы для печати чеков.
ent-PaymentTerminalFrontier = платёжный терминал Колосс-Централ
    .desc = Принимает спессо в бюджет Колосс-Централ. Загрузите чистые листы для печати чеков.
ent-PaymentTerminalNfsd = платёжный терминал ТСФ
    .desc = Принимает спессо в бюджет ТСФ. Загрузите чистые листы для печати чеков.
ent-PaymentTerminalMedical = платёжный терминал Госпиталя
    .desc = Принимает спессо в бюджет Госпиталя. Загрузите чистые листы для печати чеков.
ent-PaymentTerminalMieyo = платёжный терминал ММС
    .desc = Принимает спессо в бюджет ММС. Загрузите чистые листы для печати чеков.
ent-PaymentTerminalBlackMarket = платёжный терминал Династии Фаэтон
    .desc = Принимает спессо в бюджет Династии Фаэтон. Загрузите чистые листы для печати чеков.
dl-terminal-title = Платёжный терминал
dl-terminal-loading = Загрузка данных терминала…
dl-terminal-retrying = Ждём ответа… Повтор { $attempt } из { $total }.
dl-terminal-timeout = Сервер не ответил.
dl-terminal-retry = Повторить
dl-terminal-amount = Сумма
dl-terminal-purpose = Тип сделки
dl-terminal-currency = Валюта
dl-terminal-create = Выставить счёт
dl-terminal-pay = Подтвердить оплату
dl-terminal-cancel = Отменить счёт
dl-terminal-unbind = Отвязать терминал
dl-terminal-recipient = Получатель: { $recipient }
dl-terminal-creator = Исполнитель: { $creator }
dl-terminal-invoice = { $purpose }: { $amount }
dl-terminal-no-invoice = Счёт не выставлен.
dl-terminal-unbound = не привязан
dl-terminal-paper = Бумага: { $paper } / 20. Чеков ожидает печати: { $pending } / 100.
dl-terminal-examine = Получатель: { $recipient }. Бумаги: { $paper }. Чеков в очереди: { $pending }.
dl-terminal-bind-hint = Проведите ID-картой по свободному терминалу, чтобы привязать его к своему персонажу.
dl-terminal-swipe-hint = Для оплаты проведите ID-картой по терминалу, затем подтвердите сумму и получателя.
dl-terminal-hint = Загружайте только чистые листы. Один лист — один чек. Без бумаги чек останется в очереди.
dl-terminal-wallet = Криптокошелёк получателя: { $wallet }
dl-terminal-purpose-service = Услуга
dl-terminal-purpose-contract = Контракт
dl-terminal-purpose-medical = Медицинская помощь
dl-terminal-purpose-trade = Торговля
dl-terminal-currency-spessos = Спессо
dl-terminal-currency-contrib = CTB
dl-terminal-currency-ideas = IDEA
dl-terminal-currency-goida = GOI
dl-terminal-currency-LC = LC
dl-terminal-status-bound = Терминал привязан. Отвязать его может только привязавший персонаж.
dl-terminal-status-unbound = Привязка снята.
dl-terminal-status-cancelled = Счёт отменён.
dl-terminal-status-invoice_ready = Счёт выставлен. Сумма и получатель зафиксированы.
dl-terminal-status-paying = Проводится оплата…
dl-terminal-status-paid = Оплата подтверждена. Чек напечатан или ожидает бумаги.
dl-terminal-status-verifying = Проверяется результат оплаты. Повторного списания не будет.
dl-terminal-status-invalid_invoice = Укажите положительную сумму и допустимую валюту. Для организаций доступны только спессо.
dl-terminal-status-invoice_changed = Данные счёта не совпадают с проведённой оплатой.
dl-terminal-status-character_changed = Персонаж плательщика изменился. Проведите ID-картой заново.
dl-terminal-status-recipient_changed = Счёт получателя больше недоступен. Отмените этот счёт.
dl-terminal-status-self_transfer = Нельзя оплатить самому себе.
dl-terminal-status-insufficient_funds = Недостаточно средств. Счёт остаётся неоплаченным.
dl-terminal-status-bank_restricted = Железному человеку недоступны переводы спессо через банковский счёт.
dl-terminal-status-wallet_locked = Откройте и авторизуйте криптокошелёк через КПК, который находится при вас.
dl-terminal-status-wallet_missing = Криптокошелёк недоступен.
dl-terminal-status-unavailable = Сервис оплаты временно недоступен.
dl-terminal-status-overflow = Превышен допустимый баланс получателя. Оплата отклонена.
dl-terminal-status-blank_paper = Для чеков требуется чистый лист без текста и печатей.
dl-terminal-status-paper_full = В терминале уже 20 листов бумаги.
dl-terminal-lc-reason = Оплата через платёжный терминал
dl-terminal-research = Платёжные терминалы
dl-terminal-radio = Принята оплата за «{ $purpose }». Исполнитель: { $creator }. Сумма { $amount } поступила на счёт «{ $recipient }». Счёт №{ $invoice }.
dl-terminal-receipt-title = чек об оплате
dl-terminal-receipt = [bold]ЧЕК ОБ ОПЛАТЕ[/bold]
    Счёт: { $invoice }
    Дата: { $time }
    Получатель: { $recipient }
    Исполнитель: { $creator }
    Плательщик: { $payer }
    Тип сделки: { $purpose }
    Оплачено: { $amount }
    Статус: ОПЛАЧЕНО
