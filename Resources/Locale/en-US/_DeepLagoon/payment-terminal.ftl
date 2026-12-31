ent-PaymentTerminal = personal payment terminal
    .desc = Swipe an ID to bind it to your character. Accepts bank, crypto and LC payments. Load blank paper to print receipts.
ent-PaymentTerminalFrontier = Colossus Central payment terminal
    .desc = Accepts spessos for the Colossus Central budget. Load blank paper to print receipts.
ent-PaymentTerminalNfsd = TSF payment terminal
    .desc = Accepts spessos for the TSF budget. Load blank paper to print receipts.
ent-PaymentTerminalMedical = hospital payment terminal
    .desc = Accepts spessos for the hospital budget. Load blank paper to print receipts.
ent-PaymentTerminalMieyo = MMC payment terminal
    .desc = Accepts spessos for the MMC budget. Load blank paper to print receipts.
ent-PaymentTerminalBlackMarket = Phaethon Dynasty payment terminal
    .desc = Accepts spessos for the Phaethon Dynasty budget. Load blank paper to print receipts.
dl-terminal-title = Payment terminal
dl-terminal-loading = Loading terminal data…
dl-terminal-retrying = Waiting for server… Retry { $attempt } of { $total }.
dl-terminal-timeout = The server did not respond.
dl-terminal-retry = Retry
dl-terminal-amount = Amount
dl-terminal-purpose = Transaction type
dl-terminal-currency = Currency
dl-terminal-create = Issue invoice
dl-terminal-pay = Confirm payment
dl-terminal-cancel = Cancel invoice
dl-terminal-unbind = Unbind terminal
dl-terminal-recipient = Recipient: { $recipient }
dl-terminal-creator = Issued by: { $creator }
dl-terminal-invoice = { $purpose }: { $amount }
dl-terminal-no-invoice = No outstanding invoice.
dl-terminal-unbound = unbound
dl-terminal-paper = Paper: { $paper } / 20. Queued receipts: { $pending } / 100.
dl-terminal-examine = Recipient: { $recipient }. Paper: { $paper }. Queued receipts: { $pending }.
dl-terminal-bind-hint = Swipe an ID across the unbound terminal to bind it to your character.
dl-terminal-swipe-hint = Swipe an ID across the terminal, then confirm the amount and recipient to pay.
dl-terminal-hint = Load blank paper. Each receipt consumes one sheet. Receipts wait for paper when empty.
dl-terminal-wallet = Recipient crypto wallet: { $wallet }
dl-terminal-purpose-service = Service
dl-terminal-purpose-contract = Contract
dl-terminal-purpose-medical = Medical assistance
dl-terminal-purpose-trade = Trade
dl-terminal-currency-spessos = Spessos
dl-terminal-currency-contrib = CTB
dl-terminal-currency-ideas = IDEA
dl-terminal-currency-goida = GOI
dl-terminal-currency-LC = LC
dl-terminal-status-bound = Bound. Only the original character can unbind this terminal.
dl-terminal-status-unbound = Terminal unbound.
dl-terminal-status-cancelled = Invoice cancelled.
dl-terminal-status-invoice_ready = Invoice issued. The amount and recipient are locked.
dl-terminal-status-paying = Processing payment…
dl-terminal-status-paid = Payment confirmed. The receipt is printed or waiting for paper.
dl-terminal-status-verifying = Verifying payment. Your account will not be charged twice.
dl-terminal-status-invalid_invoice = Enter a positive amount and supported currency. Organizations only accept spessos.
dl-terminal-status-invoice_changed = Invoice details differ from the committed payment.
dl-terminal-status-character_changed = Payer character changed. Swipe your ID again.
dl-terminal-status-recipient_changed = Recipient account unavailable. Cancel this invoice.
dl-terminal-status-self_transfer = You cannot pay yourself.
dl-terminal-status-insufficient_funds = Insufficient funds. The invoice remains unpaid.
dl-terminal-status-bank_restricted = Ironman characters cannot transfer bank spessos.
dl-terminal-status-wallet_locked = Log into your crypto wallet using a PDA carried by your character.
dl-terminal-status-wallet_missing = Crypto wallet unavailable.
dl-terminal-status-unavailable = Payment service temporarily unavailable.
dl-terminal-status-overflow = Recipient balance limit exceeded. Payment rejected.
dl-terminal-status-blank_paper = Receipts require blank, unstamped paper.
dl-terminal-status-paper_full = The terminal already contains 20 sheets.
dl-terminal-lc-reason = Payment terminal transfer
dl-terminal-research = Payment terminals
dl-terminal-radio = Payment received for { $purpose }, issued by { $creator }. { $amount } credited to { $recipient }. Invoice #{ $invoice }.
dl-terminal-receipt-title = payment receipt
dl-terminal-receipt = [bold]PAYMENT RECEIPT[/bold]
    Invoice: { $invoice }
    Date: { $time }
    Recipient: { $recipient }
    Issued by: { $creator }
    Payer: { $payer }
    Transaction: { $purpose }
    Amount paid: { $amount }
    Status: PAID
