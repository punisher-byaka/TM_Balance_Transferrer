using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TMApi;

public partial class MainWindow : Window
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    private readonly AccountStore store = new();
    private List<SavedAccount> accounts = [];
    private SavedAccount? editingAccount;
    private (string Sender, string Reference)? pendingTransfer;
    private bool transferBusy;
    private bool accountStoreAvailable = true;

    public MainWindow()
    {
        InitializeComponent();
        ShowPage(TransferNav);
        try
        {
            accounts = store.Load();
        }
        catch (Exception exception) when (IsStorageError(exception))
        {
            accountStoreAvailable = AddButton.IsEnabled = false;
            ShowPage(AccountsNav);
            SetAccountStatus("Не удалось открыть список аккаунтов. Проверь доступ к файлу или восстанови список через «Импорт JSON».");
        }

        RefreshAccounts();
        Loaded += (_, _) =>
        {
            if (TransferPage.IsVisible)
            {
                Amount.Focus();
            }
        };
    }

    private void Navigate(object sender, RoutedEventArgs e) => ShowPage((Button)sender);

    private void ShowPage(Button page)
    {
        TransferPage.Visibility = page == TransferNav ? Visibility.Visible : Visibility.Collapsed;
        AccountsPage.Visibility = page == AccountsNav ? Visibility.Visible : Visibility.Collapsed;
        HelpPage.Visibility = page == HelpNav ? Visibility.Visible : Visibility.Collapsed;
        TransferNav.IsEnabled = page != TransferNav;
        AccountsNav.IsEnabled = page != AccountsNav;
        HelpNav.IsEnabled = page != HelpNav;
        PageScroll.ScrollToTop();
    }

    private void Amount_PreviewTextInput(object sender, TextCompositionEventArgs e) =>
        e.Handled = e.Text.Any(character => !char.IsAsciiDigit(character) && character != ',' && character != '.');

    private async void Review_Click(object sender, RoutedEventArgs e)
    {
        if (transferBusy)
        {
            return;
        }

        string senderKey = SenderKey.Password.Trim();
        string recipientKey = RecipientKey.Password.Trim();
        string password = PaymentPassword.Password;
        if (!MarketClient.TryParseRubles(Amount.Text, out long kopecks))
        {
            InvalidField(Amount, "Введи сумму больше нуля с точностью до двух знаков, например 125,50.");
            return;
        }

        if (!MarketClient.ValidKey(senderKey))
        {
            InvalidField(SenderKey, "Проверь API-ключ отправителя. Он должен содержать латинские буквы, цифры, дефисы или подчёркивания.");
            return;
        }

        if (!MarketClient.ValidKey(recipientKey) || string.Equals(senderKey, recipientKey, StringComparison.Ordinal))
        {
            InvalidField(RecipientKey, "Введи действующий API-ключ получателя. Ключи двух аккаунтов должны отличаться.");
            return;
        }

        if (string.IsNullOrWhiteSpace(password))
        {
            InvalidField(PaymentPassword, "Введи платёжный пароль или код 2FA отправителя.");
            return;
        }

        if (pendingTransfer is not null && MessageBox.Show(this,
            "Итог предыдущего перевода неизвестен. Продолжить подготовку нового перевода?",
            "Предыдущий перевод", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }

        SetTransferBusy(true);
        try
        {
            TransferStatus.Text = "Проверяю валюту отправителя…";
            string? currency = await MarketClient.Default.GetCurrencyAsync(senderKey);
            if (currency is null)
            {
                TransferStatus.Text = "Market.CSGO не подтвердил валюту отправителя. Проверь ключ и соединение. Запрос на перевод не отправлялся.";
                return;
            }

            if (!string.Equals(currency, "RUB", StringComparison.OrdinalIgnoreCase))
            {
                TransferStatus.Text = "Эта форма переводит рубли. Для перевода баланс отправителя должен быть в RUB.";
                return;
            }

            string amount = (kopecks / 100m).ToString("N2", Russian);
            TransferStatus.Text = "Проверь реквизиты в окне подтверждения.";
            if (MessageBox.Show(this,
                $"Сумма: {amount} ₽\nОтправитель: {DescribeAccount(senderKey)}\nПолучатель: {DescribeAccount(recipientKey)}\n\nОтправить перевод?",
                "Подтверждение перевода", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                TransferStatus.Text = "Отправка отменена.";
                return;
            }

            string reference = Guid.NewGuid().ToString("N");
            TransferStatus.Text = "Отправляю запрос в Market.CSGO…";
            bool? success = await MarketClient.Default.SendAsync(kopecks, senderKey, recipientKey, password, reference);
            PaymentPassword.Clear();
            if (success == true)
            {
                Amount.Clear();
                TransferStatus.Text = $"Market.CSGO подтвердил перевод на {amount} ₽.\nНомер запроса: {reference}";
            }
            else if (success == false)
            {
                TransferStatus.Text = "Market.CSGO отклонил перевод. Проверь платёжный пароль или код 2FA, баланс и разрешения ключа.";
            }
            else
            {
                pendingTransfer = (senderKey, reference);
                TransferStatus.Text = $"Итог перевода неизвестен. Проверь статус перед повторной отправкой.\nНомер запроса: {reference}";
            }
        }
        finally
        {
            SetTransferBusy(false);
        }
    }

    private async void CheckStatus_Click(object sender, RoutedEventArgs e)
    {
        if (transferBusy || pendingTransfer is not { } pending)
        {
            return;
        }

        SetTransferBusy(true);
        try
        {
            TransferStatus.Text = "Проверяю статус в Market.CSGO…";
            if (await MarketClient.Default.IsTransferConfirmedAsync(pending.Sender, pending.Reference))
            {
                pendingTransfer = null;
                TransferStatus.Text = $"Market.CSGO подтвердил перевод.\nНомер запроса: {pending.Reference}";
            }
            else
            {
                TransferStatus.Text = $"Перевод пока не подтверждён. Сверь историю переводов в Market.CSGO.\nНомер запроса: {pending.Reference}";
            }
        }
        finally
        {
            SetTransferBusy(false);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (transferBusy)
        {
            e.Cancel = true;
        }
    }

    private void SetTransferBusy(bool busy)
    {
        transferBusy = busy;
        TransferFields.IsEnabled = !busy;
        UpdateTransferButtons();
        CheckStatusButton.IsEnabled = !busy;
        CheckStatusButton.Visibility = pendingTransfer is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void InvalidField(Control field, string message)
    {
        TransferStatus.Text = message;
        field.Focus();
    }

    private string DescribeAccount(string key)
    {
        string suffix = key.Length > 4 ? $"ключ …{key[^4..]}" : "ключ скрыт";
        string? name = accounts.FirstOrDefault(account => account.ApiKey == key)?.AccountName;
        return string.IsNullOrWhiteSpace(name) ? suffix : $"{name} ({suffix})";
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        Amount.Clear();
        SenderKey.Clear();
        RecipientKey.Clear();
        PaymentPassword.Clear();
        if (pendingTransfer is null)
        {
            TransferStatus.Text = "Форма очищена.";
        }

        Amount.Focus();
    }

    private void TransferAccounts_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateTransferButtons();

    private void UpdateTransferButtons()
    {
        bool canUseAccount = !transferBusy && TransferAccounts.SelectedItem is SavedAccount account &&
            MarketClient.ValidKey(account.ApiKey);
        UseSender.IsEnabled = canUseAccount;
        UseRecipient.IsEnabled = canUseAccount;
    }

    private void UseSender_Click(object sender, RoutedEventArgs e)
    {
        if (TransferAccounts.SelectedItem is SavedAccount account)
        {
            SenderKey.Password = account.ApiKey;
            PaymentPassword.Password = account.PaymentPassword;
        }
    }

    private void UseRecipient_Click(object sender, RoutedEventArgs e)
    {
        if (TransferAccounts.SelectedItem is SavedAccount account)
        {
            RecipientKey.Password = account.ApiKey;
        }
    }

    private void Search_Changed(object sender, TextChangedEventArgs e) => RefreshSearch();

    private void RefreshAccounts()
    {
        TransferAccounts.ItemsSource = accounts;
        TransferAccountsEmpty.Visibility = accounts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshSearch();
    }

    private void RefreshSearch()
    {
        string query = Search.Text.Trim();
        List<SavedAccount> matches = accounts
            .Where(account => account.AccountName.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
        SavedAccounts.ItemsSource = matches;
        AccountsEmpty.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AccountsEmpty.Text = accounts.Count == 0 ? "Список пока пуст." : "Аккаунты с таким названием не найдены.";
    }

    private void SavedAccounts_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        EditButton.IsEnabled = DeleteButton.IsEnabled = SavedAccounts.SelectedItem is SavedAccount;

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (accountStoreAvailable)
        {
            OpenEditor(null);
        }
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (SavedAccounts.SelectedItem is SavedAccount account)
        {
            OpenEditor(account);
        }
    }

    private void OpenEditor(SavedAccount? account)
    {
        editingAccount = account;
        EditorHeading.Text = account is null ? "Новый аккаунт" : "Изменить аккаунт";
        AccountName.Text = account?.AccountName ?? "";
        AccountKey.Password = account?.ApiKey ?? "";
        AccountPassword.Password = account?.PaymentPassword ?? "";
        AccountOverview.Visibility = AccountStatus.Visibility = Visibility.Collapsed;
        AccountEditor.Visibility = Visibility.Visible;
        AccountName.Focus();
    }

    private void CancelEdit_Click(object sender, RoutedEventArgs e) => CloseEditor();

    private void CloseEditor()
    {
        editingAccount = null;
        AccountName.Clear();
        AccountKey.Clear();
        AccountPassword.Clear();
        AccountEditor.Visibility = Visibility.Collapsed;
        AccountOverview.Visibility = Visibility.Visible;
        AccountStatus.Visibility = Visibility.Collapsed;
    }

    private void SaveAccount_Click(object sender, RoutedEventArgs e)
    {
        string name = AccountName.Text.Trim();
        string key = AccountKey.Password.Trim();
        if (name.Length == 0 || !MarketClient.ValidKey(key))
        {
            SetAccountStatus("Укажи название и проверь API-ключ.");
            return;
        }

        var saved = new SavedAccount(name, key, AccountPassword.Password);
        var updated = accounts.ToList();
        int existing = updated.FindIndex(account => ReferenceEquals(account, editingAccount));
        if (existing < 0)
        {
            updated.Add(saved);
        }
        else
        {
            updated[existing] = saved;
        }

        SaveAccounts(updated, "Аккаунт сохранён.");
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (SavedAccounts.SelectedItem is SavedAccount selected && MessageBox.Show(this,
            $"Удалить аккаунт «{selected.AccountName}» из списка TMApi?",
            "Удаление аккаунта", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
        {
            SaveAccounts(accounts.Where(account => !ReferenceEquals(account, selected)).ToList(), "Аккаунт удалён.");
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Файл JSON (*.json)|*.json", Title = "Импорт аккаунтов" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            List<SavedAccount> imported = AccountStore.Import(dialog.FileName);
            if (!accountStoreAvailable && MessageBox.Show(this,
                "Текущее хранилище не читается. Восстановить его из выбранного JSON?",
                "Восстановление аккаунтов", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                return;
            }

            var existing = accounts.ToHashSet();
            List<SavedAccount> additions = imported.Where(existing.Add).ToList();
            SaveAccounts(accounts.Concat(additions).ToList(), $"Импорт завершён. Добавлено: {additions.Count}.");
        }
        catch (Exception exception) when (IsStorageError(exception))
        {
            SetAccountStatus("Не удалось прочитать файл. Выбери корректную резервную копию JSON из TMApi.");
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (!accountStoreAvailable)
        {
            SetAccountStatus("Сначала восстанови список аккаунтов из JSON.");
            return;
        }

        var dialog = new SaveFileDialog { FileName = "account_data.json", Filter = "Файл JSON (*.json)|*.json", Title = "Резервная копия аккаунтов" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            store.Export(dialog.FileName, accounts);
            SetAccountStatus("Резервная копия сохранена.");
            if (MessageBox.Show(this, "Скопировать путь к резервной копии?", "Резервная копия",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            {
                Clipboard.SetText(dialog.FileName);
                SetAccountStatus("Путь к резервной копии скопирован.");
            }
        }
        catch (ExternalException)
        {
            SetAccountStatus("Резервная копия сохранена. Путь не удалось скопировать.");
        }
        catch (Exception exception) when (IsStorageError(exception))
        {
            SetAccountStatus("Не удалось сохранить копию. Выбери другую папку.");
        }
    }

    private void SaveAccounts(List<SavedAccount> updated, string message)
    {
        try
        {
            store.Save(updated);
            accounts = updated;
            accountStoreAvailable = AddButton.IsEnabled = true;
            RefreshAccounts();
            CloseEditor();
            SetAccountStatus(message);
        }
        catch (Exception exception) when (IsStorageError(exception))
        {
            SetAccountStatus("Не удалось сохранить изменения. Проверь, доступна ли папка данных приложения.");
        }
    }

    private static bool IsStorageError(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or CryptographicException or JsonException;

    private void SetAccountStatus(string message)
    {
        AccountStatus.Text = message;
        AccountStatus.Visibility = Visibility.Visible;
    }

    private void OpenDocs_Click(object sender, RoutedEventArgs e) => OpenLink("https://market-old.csgo.com/docs-v2#money-send");

    private void OpenPasswordSettings_Click(object sender, RoutedEventArgs e) => OpenLink("https://market-old.csgo.com/checkout/password");

    private void OpenLink(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            MessageBox.Show(this, "Не удалось открыть браузер.", "TMApi");
        }
    }
}
