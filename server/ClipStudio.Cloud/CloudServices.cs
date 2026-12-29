using System.Reflection;
using ClipStudio.Cloud.Auth;
using ClipStudio.Cloud.Data;
using ClipStudio.Cloud.Jobs;
using ClipStudio.Cloud.Media;
using ClipStudio.Cloud.Storage;

namespace ClipStudio.Cloud;

/// <summary>Composition root: repositories, storage, media builders, job queue and rate limiters.</summary>
public sealed class CloudServices
{
    public CloudOptions Options { get; }
    public CloudDb Db { get; }
    public ClipRepository Clips { get; }
    public DeviceRepository Devices { get; }
    public ShareRepository Shares { get; }
    public JobRepository Jobs { get; }
    public UserRepository Users { get; }
    public SessionRepository Sessions { get; }
    public ClipStore Store { get; }
    public MediaTools Media { get; }
    public ThumbnailBuilder Thumbs { get; }
    public ProxyBuilder Proxies { get; }
    public Retagger Retagger { get; }
    public JobQueue Queue { get; }
    public AttemptLimiter LoginLimiter { get; } = new();
    public AttemptLimiter PinLimiter { get; } = new();
    public byte[] ShareKey { get; }
    public string Version { get; }
    public ILogger<CloudServices> ServiceLogger { get; }

    public string BaseUrl => Options.BaseUrl.TrimEnd('/');

    public CloudServices(CloudOptions options, ILoggerFactory loggerFactory)
    {
        Options = options;
        ServiceLogger = loggerFactory.CreateLogger<CloudServices>();
        Db = new CloudDb(options);
        Db.Initialize();
        Db.BootstrapAdmin(options.AdminUser, options.AdminPassword);
        ShareKey = ResolveShareKey(options, Db);

        Clips = new ClipRepository(Db);
        Devices = new DeviceRepository(Db);
        Shares = new ShareRepository(Db);
        Jobs = new JobRepository(Db);
        Users = new UserRepository(Db);
        Sessions = new SessionRepository(Db);
        Store = new ClipStore(options);
        Queue = new JobQueue(Jobs);
        Media = new MediaTools(options, loggerFactory.CreateLogger<MediaTools>());
        Thumbs = new ThumbnailBuilder(Clips, Store, Media, loggerFactory.CreateLogger<ThumbnailBuilder>());
        Proxies = new ProxyBuilder(Clips, Store, Media, options, loggerFactory.CreateLogger<ProxyBuilder>());
        Retagger = new Retagger(Clips, Store, Media, loggerFactory.CreateLogger<Retagger>());
        Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1.0";
    }

    private static byte[] ResolveShareKey(CloudOptions options, CloudDb db)
    {
        if (!string.IsNullOrWhiteSpace(options.ShareKey))
        {
            byte[] key;
            try { key = Convert.FromBase64String(options.ShareKey.Trim()); }
            catch (FormatException) { throw new InvalidOperationException("CLIPSTUDIO__SHARE_KEY must be base64-encoded 32 random bytes."); }
            if (key.Length != 32) throw new InvalidOperationException("CLIPSTUDIO__SHARE_KEY must decode to exactly 32 bytes.");
            return key;
        }
        return Convert.FromBase64String(db.GetOrCreateShareKey());
    }
}
