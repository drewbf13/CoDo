using LibGit2Sharp;
using LibGit2Sharp.Handlers;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace CoDo.Infrastructure.Git;

public sealed class GitService
{
    public string MaterializeSource(string repoUrl, string? @ref, string? subDir)
    {
        var cacheRoot = Path.Combine(Path.GetTempPath(), "codo", "repos");
        Directory.CreateDirectory(cacheRoot);

        var key = $"{repoUrl}|{@ref ?? "_default"}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).Substring(0, 16);
        var targetDir = Path.Combine(cacheRoot, hash);

        if (!RepositoryIsValid(targetDir))
        {
            CloneRepository(repoUrl, targetDir, @ref);
        }
        else
        {
            try
            {
                using var repo = new Repository(targetDir);
                FetchRepository(repo);

                if (!string.IsNullOrWhiteSpace(@ref))
                {
                    CheckoutReference(repo, @ref);
                }
                else
                {
                    PullRepository(repo);
                }
            }
            catch
            {
                CloneRepository(repoUrl, targetDir, @ref);
            }
        }

        var root = string.IsNullOrWhiteSpace(subDir)
            ? targetDir
            : Path.GetFullPath(Path.Combine(targetDir, subDir!));

        return root;
    }

    public List<string> FilterChanged(List<string> files, string repoRoot)
    {
        try
        {
            using var repo = new Repository(repoRoot);

            var headCommit = repo.Head?.Tip;
            var previousCommit = headCommit?.Parents.FirstOrDefault();
            if (headCommit is null || previousCommit is null)
            {
                return files;
            }

            var changes = repo.Diff.Compare<TreeChanges>(previousCommit.Tree, headCommit.Tree);
            var changed = changes
                .Select(change => Path.GetFullPath(Path.Combine(repoRoot, change.Path)))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var filtered = files.Where(f => changed.Contains(Path.GetFullPath(f))).ToList();
            return filtered.Count == 0 ? files : filtered;
        }
        catch (RepositoryNotFoundException)
        {
            return files;
        }
        catch
        {
            return files;
        }
    }

    private static void CloneRepository(string repoUrl, string targetDir, string? @ref)
    {
        var options = new CloneOptions
        {
            Checkout = true,
            BranchName = string.IsNullOrWhiteSpace(@ref) ? null : @ref
        };

        ConfigureFetchOptions(options.FetchOptions, repoUrl);

        var parentDir = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(targetDir));
        if (string.IsNullOrEmpty(parentDir))
        {
            throw new InvalidOperationException($"Cannot determine parent directory for '{targetDir}'.");
        }

        Directory.CreateDirectory(parentDir);
        var tempDir = Path.Combine(parentDir, $"{Path.GetFileName(targetDir)}_{Guid.NewGuid():N}");

        try
        {
            Repository.Clone(repoUrl, tempDir, options);

            if (!TryDeleteDirectory(targetDir))
            {
                TryDeleteDirectory(tempDir);
                throw new IOException($"Unable to replace cached repository at '{targetDir}'. Ensure no other process is locking files in that directory.");
            }

            Directory.Move(tempDir, targetDir);
        }
        catch
        {
            TryDeleteDirectory(tempDir);
            throw;
        }

        if (!string.IsNullOrWhiteSpace(@ref))
        {
            using var repo = new Repository(targetDir);
            CheckoutReference(repo, @ref);
        }
    }

    private static void FetchRepository(Repository repo)
    {
        var remote = repo.Network.Remotes["origin"] ?? throw new InvalidOperationException("No origin remote configured.");
        var fetchOptions = CreateFetchOptions(remote.Url);
        Commands.Fetch(repo, remote.Name, remote.FetchRefSpecs.Select(r => r.Specification), fetchOptions, null);
    }

    private static void PullRepository(Repository repo)
    {
        if (repo.Head is null || repo.Head.Tip is null || !repo.Head.IsTracking)
        {
            return;
        }

        var signature = new Signature("CoDo", "codo@example.com", DateTimeOffset.Now);
        var remote = ResolveRemote(repo, repo.Head.RemoteName);

        var pullOptions = new PullOptions
        {
            MergeOptions = new MergeOptions
            {
                FastForwardStrategy = FastForwardStrategy.FastForwardOnly
            }
        };

        ConfigureFetchOptions(pullOptions.FetchOptions, remote.Url);

        Commands.Pull(repo, signature, pullOptions);
    }

    private static void CheckoutReference(Repository repo, string refName)
    {
        var trimmed = refName.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return;
        }

        var remoteBranch = repo.Branches[$"origin/{trimmed}"];
        if (remoteBranch is not null)
        {
            var localBranch = repo.Branches[trimmed] ?? repo.CreateBranch(trimmed, remoteBranch.Tip);
            repo.Branches.Update(localBranch, updater =>
            {
                updater.Remote = remoteBranch.RemoteName ?? "origin";
                updater.UpstreamBranch = remoteBranch.CanonicalName;
            });
            Commands.Checkout(repo, localBranch);
            repo.Reset(ResetMode.Hard, remoteBranch.Tip);
            return;
        }

        var local = repo.Branches[trimmed];
        if (local is not null)
        {
            Commands.Checkout(repo, local);
            repo.Reset(ResetMode.Hard, local.Tip);
            return;
        }

        var tag = repo.Tags[trimmed];
        if (tag is not null)
        {
            var commit = repo.Lookup<Commit>(tag.Target.Id);
            Commands.Checkout(repo, commit);
            return;
        }

        if (ObjectId.TryParse(trimmed, out var objectId))
        {
            var commit = repo.Lookup<Commit>(objectId);
            if (commit is not null)
            {
                Commands.Checkout(repo, commit);
                return;
            }
        }

        throw new InvalidOperationException($"Unable to locate ref '{refName}'.");
    }

    private static FetchOptions CreateFetchOptions(string repoUrl)
    {
        var options = new FetchOptions();
        ConfigureFetchOptions(options, repoUrl);
        return options;
    }

    private static void ConfigureFetchOptions(FetchOptions options, string repoUrl)
    {
        options.Prune = true;
        options.TagFetchMode = TagFetchMode.None;
        options.CredentialsProvider = CreateCredentialsProvider(repoUrl);
    }

    private static CredentialsHandler CreateCredentialsProvider(string repoUrl)
    {
        var explicitUsername = FirstEnv("CODO_GIT_USERNAME");
        var explicitPassword = FirstEnv("CODO_GIT_PASSWORD");
        var pat = FirstEnv("CODO_GIT_PAT");

        return (url, user, types) =>
        {
            var remoteUrl = string.IsNullOrWhiteSpace(url) ? repoUrl : url;

            if (!string.IsNullOrEmpty(pat))
            {
                return CreateUsernamePassword(types, explicitUsername ?? "git", pat, remoteUrl);
            }

            if (!string.IsNullOrEmpty(explicitUsername) && explicitPassword is not null)
            {
                return CreateUsernamePassword(types, explicitUsername, explicitPassword, remoteUrl);
            }

            var helperCredentials = TryResolveViaCredentialHelpers(types, remoteUrl);
            if (helperCredentials is not null)
            {
                return helperCredentials;
            }

            if ((types & SupportedCredentialTypes.Default) != 0)
            {
                return new DefaultCredentials();
            }

            throw new LibGit2SharpException($"No username/password credentials are available for repository '{remoteUrl}'. Set CODO_GIT_USERNAME/CODO_GIT_PASSWORD, CODO_GIT_PAT, or ensure Git Credential Manager has stored credentials.");
        };
    }

    private static Credentials CreateUsernamePassword(SupportedCredentialTypes types, string username, string secret, string repoUrl)
    {
        if ((types & SupportedCredentialTypes.UsernamePassword) != 0)
        {
            return new UsernamePasswordCredentials
            {
                Username = username,
                Password = secret
            };
        }

        if ((types & SupportedCredentialTypes.Default) != 0)
        {
            return new DefaultCredentials();
        }

        throw new LibGit2SharpException($"Remote '{repoUrl}' did not accept username/password credentials.");
    }

    private static Credentials? TryResolveViaCredentialHelpers(SupportedCredentialTypes types, string remoteUrl)
    {
        if ((types & SupportedCredentialTypes.UsernamePassword) == 0)
        {
            return null;
        }

        if (!TryBuildCredentialRequest(remoteUrl, out var request))
        {
            return null;
        }

        var fromGit = TryRunGitCredential(request);
        if (fromGit is not null)
        {
            return fromGit;
        }

        var gcm = FindGitCredentialManagerExecutable();
        if (gcm is not null)
        {
            var fromGcm = TryRunCredentialHelper(gcm, "get", request);
            if (fromGcm is not null)
            {
                return fromGcm;
            }
        }

        return null;
    }

    private static bool TryBuildCredentialRequest(string remoteUrl, out string request)
    {
        request = string.Empty;
        if (!Uri.TryCreate(remoteUrl, UriKind.Absolute, out var uri))
        {
            return false;
        }

        var input = new StringBuilder();
        input.AppendLine($"url={remoteUrl}");
        input.AppendLine($"protocol={uri.Scheme}");
        input.AppendLine($"host={uri.Host}");

        if (!uri.IsDefaultPort)
        {
            input.AppendLine($"port={uri.Port}");
        }

        if (!string.IsNullOrEmpty(uri.AbsolutePath) && uri.AbsolutePath != "/")
        {
            var path = uri.AbsolutePath.TrimStart('/');
            if (!string.IsNullOrEmpty(path))
            {
                input.AppendLine($"path={path}");
            }
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            var user = uri.UserInfo.Split(':')[0];
            if (!string.IsNullOrEmpty(user))
            {
                input.AppendLine($"username={Uri.UnescapeDataString(user)}");
            }
        }

        input.AppendLine();
        request = input.ToString();
        return true;
    }

    private static Credentials? TryRunGitCredential(string request)
    {
        var gitExecutable = TryLocateExecutableOnPath("git") ?? TryLocateExecutableOnPath("git.exe");
        if (gitExecutable is null)
        {
            return null;
        }

        return TryRunCredentialHelper(gitExecutable, "credential fill", request);
    }

    private static Credentials? TryRunCredentialHelper(string executable, string command, string request)
    {
        var psi = new ProcessStartInfo(executable, command)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = Process.Start(psi);
        if (process is null)
        {
            return null;
        }

        process.StandardInput.Write(request);
        process.StandardInput.Flush();
        process.StandardInput.Close();

        var output = process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();

        var exited = process.WaitForExit((int)TimeSpan.FromSeconds(30).TotalMilliseconds);
        if (!exited)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // ignore
            }

            return null;
        }

        if (process.ExitCode != 0)
        {
            return null;
        }

        return ExtractCredentials(output);
    }

    private static Credentials? ExtractCredentials(string output)
    {
        var entries = ParseCredentialOutput(output);
        if (entries.TryGetValue("username", out var username) && entries.TryGetValue("password", out var password))
        {
            return new UsernamePasswordCredentials
            {
                Username = username,
                Password = password
            };
        }

        return null;
    }

    private static Dictionary<string, string> ParseCredentialOutput(string output)
    {
        var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(output))
        {
            return entries;
        }

        using var reader = new StringReader(output);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var separatorIndex = line.IndexOf('=');
            if (separatorIndex <= 0)
            {
                continue;
            }

            var key = line[..separatorIndex];
            var value = line[(separatorIndex + 1)..];
            entries[key] = value;
        }

        return entries;
    }

    private static string? FindGitCredentialManagerExecutable()
    {
        var overridePaths = new[]
        {
            FirstEnv("CODO_GCM_PATH", "GCM_CREDENTIAL_MANAGER_PATH")
        };

        foreach (var candidate in overridePaths)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
            {
                return candidate;
            }
        }

        var names = new[]
        {
            "git-credential-manager-core",
            "git-credential-manager",
            "git-credential-manager-core.exe",
            "git-credential-manager.exe"
        };

        foreach (var name in names)
        {
            var resolved = TryLocateExecutableOnPath(name);
            if (resolved is not null)
            {
                return resolved;
            }
        }

        if (OperatingSystem.IsWindows())
        {
            var fallbackRoots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };

            foreach (var root in fallbackRoots)
            {
                if (string.IsNullOrWhiteSpace(root))
                {
                    continue;
                }

                var potential = Path.Combine(root, "Git", "mingw64", "libexec", "git-core", "git-credential-manager-core.exe");
                if (File.Exists(potential))
                {
                    return potential;
                }
            }
        }

        return null;
    }

    private static string? TryLocateExecutableOnPath(string name)
    {
        var pathEnvironment = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnvironment))
        {
            return null;
        }

        var candidateNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            name
        };

        if (OperatingSystem.IsWindows() && !Path.HasExtension(name))
        {
            var pathext = Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD";
            foreach (var ext in pathext.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                candidateNames.Add(name + ext);
            }
        }

        foreach (var directory in pathEnvironment.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(directory))
            {
                continue;
            }

            var trimmed = directory.Trim().Trim('"');
            foreach (var candidateName in candidateNames)
            {
                var candidatePath = Path.Combine(trimmed, candidateName);
                if (File.Exists(candidatePath))
                {
                    return candidatePath;
                }
            }
        }

        return null;
    }

    private static Remote ResolveRemote(Repository repo, string? preferredName)
    {
        if (!string.IsNullOrEmpty(preferredName))
        {
            var preferred = repo.Network.Remotes[preferredName];
            if (preferred is not null)
            {
                return preferred;
            }
        }

        var origin = repo.Network.Remotes["origin"];
        if (origin is not null)
        {
            return origin;
        }

        var first = repo.Network.Remotes.FirstOrDefault();
        if (first is not null)
        {
            return first;
        }

        throw new InvalidOperationException("No remotes configured for repository. Unable to perform fetch/pull operations.");
    }

    private static bool RepositoryIsValid(string targetDir)
    {
        return Directory.Exists(targetDir) && Repository.IsValid(targetDir);
    }

    private static bool TryDeleteDirectory(string targetDir)
    {
        if (!Directory.Exists(targetDir))
        {
            return true;
        }

        try
        {
            var root = new DirectoryInfo(targetDir);
            MakeWritable(root);
            root.Delete(recursive: true);
            return true;
        }
        catch
        {
            try
            {
                var fallback = targetDir + "_stale_" + Guid.NewGuid().ToString("N");
                Directory.Move(targetDir, fallback);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private static void MakeWritable(DirectoryInfo directory)
    {
        try
        {
            directory.Attributes = FileAttributes.Directory;
        }
        catch
        {
            // ignore
        }

        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            try
            {
                entry.Attributes = entry is DirectoryInfo ? FileAttributes.Directory : FileAttributes.Normal;
            }
            catch
            {
                // ignore
            }

            if (entry is DirectoryInfo subDir)
            {
                MakeWritable(subDir);
            }
        }
    }

    private static string? FirstEnv(params string[] keys)
    {
        foreach (var key in keys)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            var value = Environment.GetEnvironmentVariable(key);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }
}

