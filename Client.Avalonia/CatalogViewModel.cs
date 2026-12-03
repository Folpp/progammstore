using Client.Data.Remote;
using System.Data.Common;
using Avalonia.Media.Imaging;
using Client.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Shared.Contracts;

namespace ProgramHub.Desktop;

public partial class CatalogViewModel(IProgramService programs, IUserService users, MyProgramsViewModel myPrograms,
    IProgramLaunchService launcher, ProcessesViewModel processes,
    ILikeService likes, ISubscriptionService subscriptions, ILibraryService library, IProgramDownloadService? downloads = null) : ObservableObject, IDisposable
{
    private AccountDto? account;
    private byte[]? avatarBytes;
    private CatalogQuery appliedQuery = new(CatalogSort.New);
    private CatalogSection section;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LikeLabel))]
    private bool liked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveLabel))]
    private bool saved;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SubscriptionLabel))]
    private bool subscribed;

    [ObservableProperty] private IReadOnlyList<SubscribedAuthor> subscribedAuthors = [];
    [ObservableProperty] private string emptyCatalogMessage = "Программы не найдены.";
    public string LikeLabel => Liked ? "Убрать лайк" : "Поставить лайк";
    public string SaveLabel => Saved ? "Убрать из сохранённого" : "Сохранить";
    public string SubscriptionLabel => Subscribed ? "Отписаться" : "Подписаться";
    public bool ShowSubscriptions => section == CatalogSection.Subscriptions;

    [ObservableProperty] private string search = "";
    [ObservableProperty] private IReadOnlyList<CategoryDto> categories = [];
    [ObservableProperty] private CategoryDto? selectedCategory;
    [ObservableProperty] private TypeFilter? selectedType = TypeFilters[0];
    [ObservableProperty] private IReadOnlyList<ProgramSummary> entries = [];
    [ObservableProperty] private bool hasNext;
    [ObservableProperty] private bool hasPrevious;
    [ObservableProperty] private string heading = "Новое";
    [ObservableProperty] private string? error;
    [ObservableProperty] private string? notice;
    [ObservableProperty] private string bio = "";
    [ObservableProperty] private Bitmap? avatar;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Ready), nameof(CanNavigate))]
    private bool busy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCatalog), nameof(ShowProgram), nameof(LaunchWarning))]
    private ProgramDetails? program;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCatalog), nameof(ShowProfile), nameof(IsOwnProfile))]
    private AuthorProfile? profile;

    [ObservableProperty] private bool editing;
    [ObservableProperty] private Bitmap? programIcon;
    [ObservableProperty] private IReadOnlyList<Bitmap> programScreenshots = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCatalog))]
    private bool showMyPrograms;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCatalog))]
    private bool showProcesses;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLaunch), nameof(LaunchStatus))]
    private LaunchAvailability? availability;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLaunch))]
    private bool launchConfirmation;

    public bool CanLaunch => Availability?.CanLaunch == true && !LaunchConfirmation;
    public string LaunchWarning => Program?.Summary.Type == ProgramType.Web
        ? "Код страницы будет выполняться в браузере. Открывайте пакеты авторов, которым доверяете."
        : "Программа запустится с вашими правами Windows. Она сможет читать и изменять доступные вам файлы. Продолжайте, только если доверяете автору и этому пакету.";
    public string LaunchStatus => Availability?.Message ?? "";
    public MyProgramsViewModel MyPrograms => myPrograms;
    public ProcessesViewModel Processes => processes;
    public bool CanNavigate => Ready && !MyPrograms.Busy;


    public bool Ready => !Busy;
    public bool ShowCatalog => Program is null && Profile is null && !ShowMyPrograms && !ShowProcesses;
    public bool ShowProgram => Program is not null;
    public bool ShowProfile => Profile is not null;
    public bool IsOwnProfile => Profile is not null && Profile.Id == account?.Id;
    public string AccountName => account?.UserName ?? "";
    public string AccountRole => account?.Role.ToString() ?? "";
    public IReadOnlyList<TypeFilter> Types => TypeFilters;
    public string Platforms => string.Join(", ", Program?.Platforms ?? []);
    public string Tags => string.Join(", ", Program?.Tags ?? []);
    public IAsyncRelayCommand LogoutCommand { get; private set; } = null!;

    private static readonly TypeFilter[] TypeFilters = [new(null, "Все типы"),
        .. Enum.GetValues<ProgramType>().Select(type => new TypeFilter(type, type.ToString().ToLowerInvariant()))];

    public async Task InitializeAsync(AccountDto currentAccount, IAsyncRelayCommand logoutCommand)
    {
        account = currentAccount;
        MyPrograms.PropertyChanged += MyProgramsPropertyChanged;
        LogoutCommand = logoutCommand;
        OnPropertyChanged(nameof(AccountName));
        OnPropertyChanged(nameof(AccountRole));
        OnPropertyChanged(nameof(LogoutCommand));
        await RunAsync(async () =>
        {
            Categories = [new CategoryDto(0, "Все категории"), .. await programs.GetCategoriesAsync()];
            SelectedCategory = Categories[0];
            await LoadCatalogAsync(appliedQuery);
        });
    }

    private void MyProgramsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs change)
    {
        if (change.PropertyName == nameof(MyProgramsViewModel.Busy))
            OnPropertyChanged(nameof(CanNavigate));
    }

    [RelayCommand]
    private Task OpenMyProgramsAsync()
    {
        if (ShowMyPrograms)
            return Task.CompletedTask;
        LeaveProcesses();
        ClearProfile();
        SetProgram(null);
        ShowMyPrograms = true;
        return MyPrograms.OpenAsync();
    }

    [RelayCommand] private Task OpenNewAsync() => OpenCatalogAsync(CatalogSort.New);
    [RelayCommand] private Task OpenPopularAsync() => OpenCatalogAsync(CatalogSort.Popular);
    [RelayCommand] private Task OpenSubscriptionsAsync() => OpenCatalogAsync(CatalogSort.New, CatalogSection.Subscriptions);
    [RelayCommand] private Task OpenSavedAsync() => OpenCatalogAsync(CatalogSort.New, CatalogSection.Saved);
    [RelayCommand] private Task ApplyFiltersAsync() => OpenCatalogAsync(appliedQuery.Sort, section);
    [RelayCommand] private Task NextAsync() => HasNext ? RunAsync(() => LoadCatalogAsync(appliedQuery with { Page = appliedQuery.Page + 1 }, section)) : Task.CompletedTask;
    [RelayCommand] private Task PreviousAsync() => HasPrevious ? RunAsync(() => LoadCatalogAsync(appliedQuery with { Page = appliedQuery.Page - 1 }, section)) : Task.CompletedTask;

    private Task OpenCatalogAsync(CatalogSort sort, CatalogSection destination = CatalogSection.Main) => RunAsync(() => LoadCatalogAsync(new CatalogQuery(
        sort, Search, SelectedCategory?.Id is > 0 ? SelectedCategory.Id : null, SelectedType?.Value), destination));

    private async Task LoadCatalogAsync(CatalogQuery query, CatalogSection destination = CatalogSection.Main)
    {
        var result = destination switch
        {
            CatalogSection.Subscriptions => await subscriptions.GetFeedAsync(query),
            CatalogSection.Saved => await library.GetSavedAsync(query),
            _ => await programs.BrowseAsync(query)
        };
        SubscribedAuthors = destination == CatalogSection.Subscriptions ? await subscriptions.GetAuthorsAsync() : [];
        section = destination;
        OnPropertyChanged(nameof(ShowSubscriptions));
        EmptyCatalogMessage = destination switch
        {
            CatalogSection.Subscriptions when SubscribedAuthors.Count == 0 => "Подпишитесь на автора, чтобы увидеть его программы здесь.",
            CatalogSection.Saved when string.IsNullOrWhiteSpace(query.Search) && query.CategoryId is null && query.Type is null
                => "Сохраните программу из её карточки, чтобы найти её здесь.",
            _ => "Программы не найдены."
        };
        appliedQuery = query;
        LeaveProcesses();
        LeaveMyPrograms();
        Heading = destination switch
        {
            CatalogSection.Subscriptions => "Подписки",
            CatalogSection.Saved => "Сохранённое",
            _ => query.Sort == CatalogSort.New ? "Новое" : "Популярное"
        };
        Entries = result.Programs;
        HasNext = result.HasNext;
        HasPrevious = query.Page > 0;
        ClearProfile();
        SetProgram(null);
    }

    [RelayCommand]
    private Task OpenProgramAsync(ProgramSummary? summary) => summary is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var result = await programs.GetAsync(summary.Id);
        if (result is null)
        {
            Error = "Программа больше недоступна.";
            return;
        }

        LeaveProcesses();
        var like = await likes.GetLikeAsync(summary.Id);
        var isSaved = await library.IsSavedAsync(summary.Id);
        SetProgram(result with { Summary = result.Summary with { Likes = like.Count } });
        Liked = like.IsLiked;
        Saved = isSaved;
        Availability = await launcher.InspectAsync(summary.Id);
        OnPropertyChanged(nameof(Platforms));
        OnPropertyChanged(nameof(Tags));
        ClearProfile();
    });

    public Task DownloadCurrentProgramAsync(Stream destination) => Program is not { } item
        ? Task.CompletedTask
        : RunAsync(async () =>
        {
            await (downloads ?? throw new LaunchException("Скачивание недоступно в этой конфигурации."))
                .DownloadCurrentAsync(item.Summary.Id, destination);
            Notice = "Архив программы скачан.";
        });

    [RelayCommand]
    private Task ToggleLikeAsync() => Program is not { } item ? Task.CompletedTask : RunAsync(async () =>
    {
        var state = await likes.SetLikeAsync(item.Summary.Id, !Liked);
        Liked = state.IsLiked;
        Program = item with { Summary = item.Summary with { Likes = state.Count } };
    });

    [RelayCommand]
    private Task ToggleSavedAsync() => Program is not { } item ? Task.CompletedTask : RunAsync(async () =>
    {
        var next = !Saved;
        await library.SetSavedAsync(item.Summary.Id, next);
        Saved = next;
    });

    [RelayCommand]
    private Task ToggleSubscriptionAsync() => Profile is not { } author || IsOwnProfile ? Task.CompletedTask : RunAsync(async () =>
    {
        var state = await subscriptions.SetSubscriptionAsync(author.Id, !Subscribed);
        Subscribed = state.IsSubscribed;
        Profile = author with { SubscriberCount = state.Count };
    });

    [RelayCommand]
    private Task OpenSubscribedAuthorAsync(SubscribedAuthor? author) =>
        author is null ? Task.CompletedTask : OpenProfileAsync(author.Id);

    [RelayCommand]
    private void OpenProcesses()
    {
        if (account is { } current)
            ShowProcessList(current.Id);
    }

    private void ShowProcessList(Guid ownerId, Guid? selectedId = null)
    {
        LeaveMyPrograms();
        SetProgram(null);
        ClearProfile();
        ShowProcesses = true;
        Processes.Open(ownerId, selectedId);
    }

    [RelayCommand]
    private Task LaunchProgramAsync()
    {
        if (Availability?.CanLaunch != true)
            return Task.CompletedTask;
        if (Availability.RequiresConsent)
        {
            LaunchConfirmation = true;
            return Task.CompletedTask;
        }
        return StartProgramAsync(consentGranted: false);
    }

    [RelayCommand] private Task ConfirmLaunchAsync() => LaunchConfirmation ? StartProgramAsync(consentGranted: true) : Task.CompletedTask;
    [RelayCommand] private void CancelLaunch() => LaunchConfirmation = false;

    private Task StartProgramAsync(bool consentGranted)
    {
        if (Availability?.Target is not { } target || account is not { } current)
            return Task.CompletedTask;

        LaunchConfirmation = false;
        return RunAsync(async () =>
        {
            var result = await Task.Run(() => launcher.LaunchAsync(target, consentGranted));
            ShowProcessList(current.Id, result.RunId);
            Notice = result.Notice;
        });
    }

    [RelayCommand] private Task OpenProgramAuthorAsync() => Program is { } item ? OpenProfileAsync(item.Summary.AuthorId) : Task.CompletedTask;
    [RelayCommand] private Task OpenOwnProfileAsync() => account is { } current ? OpenProfileAsync(current.Id) : Task.CompletedTask;

    private Task OpenProfileAsync(Guid id) => RunAsync(() => LoadProfileAsync(id));

    private async Task LoadProfileAsync(Guid id)
    {
        var author = await users.GetProfileAsync(id);
        if (author is null)
        {
            Error = "Профиль автора не найден.";
            return;
        }

        LeaveProcesses();
        LeaveMyPrograms();
        SetAvatar(author.Avatar);
        Bio = author.Bio;
        Editing = false;
        var subscription = await subscriptions.GetSubscriptionAsync(id);
        Subscribed = subscription.IsSubscribed;
        Profile = author with { SubscriberCount = subscription.Count };
        SetProgram(null);
    }

    [RelayCommand]
    private void EditProfile()
    {
        if (IsOwnProfile)
            Editing = true;
    }

    [RelayCommand]
    private void CancelEdit()
    {
        if (Profile is not { } author)
            return;

        Bio = author.Bio;
        SetAvatar(author.Avatar);
        Editing = false;
        Error = Notice = null;
    }

    [RelayCommand] private void RemoveAvatar() => SetAvatar(null);

    public Task ChooseAvatarAsync(Func<Task<byte[]?>> choose) => RunAsync(async () =>
    {
        var image = await choose();
        if (image is not null)
            SetAvatar(image);
    });

    [RelayCommand]
    private Task SaveProfileAsync() => !IsOwnProfile || !Editing ? Task.CompletedTask : RunAsync(async () =>
    {
        var result = await users.UpdateMyProfileAsync(new UpdateProfile(Bio ?? "", avatarBytes));
        if (result is not null)
        {
            Error = result switch
            {
                ProfileError.BioTooLong => "Описание должно содержать не более 500 символов.",
                ProfileError.InvalidAvatar => "Не удалось сохранить изображение аватара.",
                ProfileError.SessionExpired => "Сессия истекла. Выйдите из аккаунта и войдите снова.",
                _ => "Сохранение профиля недоступно."
            };
            return;
        }

        await LoadProfileAsync(account!.Id);
        Notice = "Профиль обновлён.";
    });

    private async Task RunAsync(Func<Task> action)
    {
        if (Busy)
            return;

        Busy = true;
        Error = Notice = null;
        try { await action(); }
        catch (RemoteApiException exception) { Error = exception.Message; }
        catch (SocialException exception) { Error = exception.Message; }
        catch (LaunchException exception) { Error = exception.Message; }
        catch (PublicationException exception) { Error = exception.Message; }
        catch (InvalidDataException exception) { Error = exception.Message; }
        catch (Exception exception) when (exception is DbException or IOException or UnauthorizedAccessException
            || exception.InnerException is DbException)
        {
            Error = "Не удалось прочитать или сохранить локальные данные. Попробуйте ещё раз.";
        }
        finally { Busy = false; }
    }

    private void ClearProfile()
    {
        Profile = null;
        Editing = false;
        SetAvatar(null);
    }

    private void SetAvatar(byte[]? bytes)
    {
        using var stream = bytes is null ? null : new MemoryStream(bytes, writable: false);
        var previous = Avatar;
        Avatar = stream is null ? null : new Bitmap(stream);
        avatarBytes = bytes;
        previous?.Dispose();
    }

    private void LeaveProcesses()
    {
        if (ShowProcesses)
            Processes.Close();
        ShowProcesses = false;
    }

    private void LeaveMyPrograms()
    {
        if (ShowMyPrograms)
            MyPrograms.CancelEditCommand.Execute(null);
        ShowMyPrograms = false;
    }

    private void SetProgram(ProgramDetails? details)
    {
        Availability = null;
        LaunchConfirmation = false;
        Program = details;
        ProgramIcon?.Dispose();
        foreach (var screenshot in ProgramScreenshots)
            screenshot.Dispose();

        ProgramIcon = Decode(details?.Media?.Icon);
        ProgramScreenshots = details?.Media?.Screenshots.Select(Decode).OfType<Bitmap>().ToArray() ?? [];
    }

    private static Bitmap? Decode(byte[]? bytes)
    {
        if (bytes is null)
            return null;

        using var stream = new MemoryStream(bytes, writable: false);
        try { return new Bitmap(stream); }
        catch (ArgumentException) { return null; }
    }

    public void Dispose()
    {
        MyPrograms.PropertyChanged -= MyProgramsPropertyChanged;
        MyPrograms.Dispose();
        Processes.Dispose();
        Avatar?.Dispose();
        ProgramIcon?.Dispose();
        foreach (var screenshot in ProgramScreenshots)
            screenshot.Dispose();
    }

    private enum CatalogSection { Main, Subscriptions, Saved }

    public sealed record TypeFilter(ProgramType? Value, string Label);
}
