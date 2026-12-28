// ADR-0057. An APK-installed, one-command launcher. No shell as root, no global
// mounts and no user request parsing until all uid/gid and capability drops.
#define _GNU_SOURCE
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <grp.h>
#include <limits.h>
#include <linux/capability.h>
#include <poll.h>
#include <sched.h>
#include <signal.h>
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/mount.h>
#include <sys/signalfd.h>
#include <sys/prctl.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/syscall.h>
#include <sys/un.h>
#include <sys/wait.h>
#include <unistd.h>

#define PACKAGE "io.github.maiji1990.dshmobile"
#define BASE "/mnt/debian"
#define SLOT "/mnt/stage"
#define HARDEN (MS_NOSUID | MS_NODEV)
#define DATA (HARDEN | MS_NOEXEC)
#define MAX_FRAME (256 * 1024)
#define MAX_FIELDS 1536
static int peer = -1;
static uid_t app;
static int userdir;

static void fail(const char *code) __attribute__((noreturn));
static void fail(const char *code) {
    // Never log paths, argv, environment or the contents of a request.
    int saved = errno;
    dprintf(peer >= 0 ? peer : STDOUT_FILENO, "%s\n", code);
    dprintf(STDERR_FILENO, "dsh-chroot: %s errno=%d\n", code, saved);
    _exit(125);
}

static int number(const char *s) {
    char *end;
    unsigned long n = strtoul(s, &end, 10);
    if (!*s || *end || n == 0 || n > INT_MAX || *s < '1' || *s > '9')
        fail("CHROOT_BAD_IDENTITY");
    return (int)n;
}

static void check_package(const char *pkg) {
    size_t len = strlen(PACKAGE);
    if (strncmp(pkg, PACKAGE, len) || (pkg[len] && pkg[len] != '.') ||
        strlen(pkg) > 120 || strstr(pkg, "..") || pkg[strlen(pkg)-1] == '.' ||
        strspn(pkg, "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_.") != strlen(pkg) ||
        app % 100000 < 10000 || app % 100000 > 19999)
        fail("CHROOT_BAD_IDENTITY");
}

static void close_extra_fds(void) {
    DIR *dir = opendir("/proc/self/fd");
    if (!dir) fail("CHROOT_FD_FAILED");
    struct dirent *entry;
    while ((entry = readdir(dir))) {
        int fd = atoi(entry->d_name);
        if (fd > 2 && fd != dirfd(dir) && fd != peer)
            syscall(__NR_close, fd);
    }
    closedir(dir);
}

// Follow no path component supplied by the mutable application tree. Pin
// both ends of a mount, including targets inside the Debian layer.
static int directory(int parent, const char *relative, bool owned) {
    char name[PATH_MAX];
    if (strlen(relative) >= sizeof(name)) fail("CHROOT_PATH_INVALID");
    strcpy(name, relative);
    int current = dup(parent);
    char *rest = name, *part;
    while ((part = strsep(&rest, "/"))) {
        if (!*part || !strcmp(part, ".") || !strcmp(part, "..")) fail("CHROOT_PATH_INVALID");
        int fd = openat(current, part, O_DIRECTORY | O_PATH | O_NOFOLLOW | O_CLOEXEC);
        struct stat st;
        if (fd < 0 || fstat(fd, &st) < 0 || (owned && st.st_uid != app))
            fail("CHROOT_PATH_INVALID");
        close(current);
        current = fd;
    }
    return current;
}

static void fd_name(char path[64], int fd) {
    snprintf(path, 64, "/proc/self/fd/%d", fd);
}

static void make_dir(const char *path, mode_t mode) {
    if (mkdir(path, mode) != 0) fail("CHROOT_MOUNT_FAILED");
}

static void bind_restricted(const char *source, const char *target, unsigned long flags) {
    if (mount(source, target, NULL, MS_BIND, NULL) ||
        mount(NULL, target, NULL, MS_REMOUNT | MS_BIND | flags, NULL))
        fail("CHROOT_BIND_FAILED");
}

static void bind_app(const char *source, const char *target, bool readonly) {
    int fd = directory(userdir, source, true);
    char name[64];
    fd_name(name, fd);
    bind_restricted(name, target, HARDEN | (readonly ? MS_RDONLY : 0));
    close(fd);
}

// Only create directories on a fresh, root-owned tmpfs in our private namespace.
// Construct and harden a complete mount here, then move it onto a pinned target.
static void place(int root, const char *target) {
    int fd = directory(root, target, false);
    char path[64];
    fd_name(path, fd);
    if (mount(SLOT, path, NULL, MS_MOVE, NULL)) fail("CHROOT_MOUNT_FAILED");
    close(fd);
}

static void scratch(const char *options) {
    if (mount("tmpfs", SLOT, "tmpfs", DATA, options)) fail("CHROOT_TMPFS_FAILED");
}

static void devices(void) {
    scratch("mode=755,size=32m");
    const char *names[] = {"null", "zero", "full", "random", "urandom"};
    for (size_t i = 0; i < sizeof(names) / sizeof(*names); i++) {
        char from[64], to[64];
        snprintf(from, sizeof(from), "/dev/%s", names[i]);
        snprintf(to, sizeof(to), SLOT "/%s", names[i]);
        int fd = open(to, O_CREAT | O_EXCL | O_WRONLY | O_CLOEXEC, 0600);
        if (fd == -1) fail("CHROOT_DEVICE_FAILED");
        close(fd);
        bind_restricted(from, to, MS_NOSUID | MS_NOEXEC);
    }
    make_dir(SLOT "/shm", 01777);
    make_dir(SLOT "/pts", 0755);
    if (mount("devpts", SLOT "/pts", "devpts", MS_NOSUID | MS_NOEXEC,
              "newinstance,ptmxmode=0666,mode=0600") ||
        symlink("pts/ptmx", SLOT "/ptmx") || symlink("/proc/self/fd", SLOT "/fd") ||
        symlink("fd/0", SLOT "/stdin") || symlink("fd/1", SLOT "/stdout") ||
        symlink("fd/2", SLOT "/stderr"))
        fail("CHROOT_DEVICE_FAILED");
}

static void enter(const char *pkg) {
    if (unshare(CLONE_NEWNS) || mount(NULL, "/", NULL, MS_REC | MS_PRIVATE, NULL))
        fail("CHROOT_NAMESPACE_UNAVAILABLE");
    if (chdir("/") || mount("tmpfs", "/mnt", "tmpfs", DATA, "mode=700,size=1m"))
        fail("CHROOT_TMPFS_FAILED");
    umask(0);
    make_dir(BASE, 0755);
    make_dir(SLOT, 0755);

    // An app's mount namespace may expose /data/user/0 as a tmpfs symlink to /data/data.
    // Open the real directory directly; both fixed roots are still opened with O_NOFOLLOW.
    int profile = -1;
    uid_t user = app / 100000;
    if (user == 0) profile = open("/data/data", O_DIRECTORY | O_PATH | O_NOFOLLOW | O_CLOEXEC);
    if (profile < 0) {
        char prefix[64];
        snprintf(prefix, sizeof(prefix), "/data/user/%u", user);
        profile = open(prefix, O_DIRECTORY | O_PATH | O_NOFOLLOW | O_CLOEXEC);
    }
    if (profile < 0) fail("CHROOT_BAD_IDENTITY");
    userdir = directory(profile, pkg, true);
    close(profile);

    bind_app("files/runtime/runtime-current/base", BASE, true);
    int root = open(BASE, O_PATH | O_DIRECTORY | O_CLOEXEC);
    if (root < 0) fail("CHROOT_PATH_INVALID");
    bind_app("files/runtime/runtime-current/base/root", SLOT, false);
    place(root, "root");
    bind_app("files/user-data", SLOT, false);
    place(root, "root/projects");
    bind_app("cache/npm-cache", SLOT, false);
    place(root, "root/.npm");
    bind_app("files/runtime/runtime-current/node", SLOT, true);
    place(root, "usr/local");

    scratch("mode=755,size=1m");
    make_dir(SLOT "/dshapp", 0755);
    make_dir(SLOT "/dshapp/runtime", 0755);
    make_dir(SLOT "/dshmobile", 0755);
    make_dir(SLOT "/dshmobile-cache", 0755);
    make_dir(SLOT "/pilot", 0755);
    bind_app("files/runtime/runtime-current/dsh", SLOT "/dshapp/runtime", true);
    bind_app("files/dshmobile", SLOT "/dshmobile", true);
    bind_app("files/guest-cache", SLOT "/dshmobile-cache", false);
    bind_app("files/pilot", SLOT "/pilot", false);
    place(root, "opt");
    close(userdir);

    devices();
    place(root, "dev");
    bind_restricted("/proc", SLOT, DATA | MS_RDONLY);
    place(root, "proc");
    scratch("mode=1777,size=256m");
    place(root, "tmp");
    scratch("mode=755,size=8m");
    place(root, "run");

    if (fchdir(root) || chroot(".") || chdir("/")) fail("CHROOT_ENTER_FAILED");
    close(root);
    umask(0077);
    close_extra_fds();
}

static void drop(void) {
    // No ambient authority from adbd/su or a saved privileged ID.
    if (prctl(PR_SET_NO_NEW_PRIVS, 1, 0, 0, 0) || prctl(PR_SET_KEEPCAPS, 0, 0, 0, 0) ||
        setgroups(0, NULL)) fail("CHROOT_DROP_FAILED");
    for (int cap = 0; cap < 64; cap++) {
        if (prctl(PR_CAPBSET_DROP, cap, 0, 0, 0) < 0) {
            if (errno == EINVAL) break;
            fail("CHROOT_DROP_FAILED");
        }
    }
    struct __user_cap_header_struct header = {_LINUX_CAPABILITY_VERSION_3, 0};
    struct __user_cap_data_struct bits[2] = {{0}};
    uid_t r, e, s;
    gid_t gr, ge, gs;
    if (setresgid(app, app, app) || setresuid(app, app, app) ||
        syscall(__NR_capset, &header, bits) || syscall(__NR_capget, &header, bits) ||
        bits[0].permitted || bits[1].permitted || bits[0].effective || bits[1].effective ||
        bits[0].inheritable || bits[1].inheritable ||
        getresuid(&r, &e, &s) || r != app || e != app || s != app ||
        getresgid(&gr, &ge, &gs) || gr != app || ge != app || gs != app ||
        getgroups(0, NULL) != 0 || prctl(PR_GET_NO_NEW_PRIVS, 0, 0, 0, 0) != 1 ||
        prctl(PR_SET_DUMPABLE, 0, 0, 0, 0))
        fail("CHROOT_DROP_FAILED");
}

static bool read_full(int fd, void *data, size_t count) {
    char *p = data;
    while (count) {
        ssize_t n = TEMP_FAILURE_RETRY(read(fd, p, count));
        if (n <= 0) return false;
        count -= n;
        p += n;
    }
    return true;
}

// Reap detached workers throughout a long WebUI session. Never reap the leader
// before signalling its group: its PID must remain reserved until cleanup.
static bool leader_exited(pid_t leader) {
    for (;;) {
        siginfo_t info = {0};
        if (TEMP_FAILURE_RETRY(waitid(P_ALL, 0, &info, WEXITED | WNOHANG | WNOWAIT))) return true;
        if (!info.si_pid) return false;
        if (info.si_pid == leader) return true;
        if (TEMP_FAILURE_RETRY(waitpid(info.si_pid, NULL, 0)) < 0) return true;
    }
}

static bool ended(pid_t pid) {
    siginfo_t info = {0};
    return !waitid(P_PID, pid, &info, WEXITED | WNOHANG | WNOWAIT) && info.si_pid == pid;
}

// With PR_SET_CHILD_SUBREAPER even a setsid() grandchild becomes our child on
// orphaning. On Android /proc/.../children is frequently unavailable. Only
// signal direct children. No concurrent waiter can recycle a child PID here.
static bool reap_adopted(void) {
    for (int attempt = 0; attempt < 40; attempt++) {
        pid_t reaped;
        do { reaped = waitpid(-1, NULL, WNOHANG); } while (reaped > 0);
        if (reaped == -1 && errno == ECHILD) return true;
        DIR *proc = opendir("/proc");
        if (!proc) return false;
        struct dirent *entry;
        while ((entry = readdir(proc))) {
            if (entry->d_name[0] < '1' || entry->d_name[0] > '9') continue;
            int pid = atoi(entry->d_name);
            char name[64], buffer[512];
            snprintf(name, sizeof(name), "/proc/%d/stat", pid);
            int fd = open(name, O_RDONLY | O_CLOEXEC);
            if (fd < 0) continue;
            ssize_t n = read(fd, buffer, sizeof(buffer) - 1);
            close(fd);
            if (n <= 0) continue;
            buffer[n] = 0;
            char *end = strrchr(buffer, ')');
            int parent;
            if (end && sscanf(end, ") %*c %d", &parent) == 1 && parent == getpid())
                kill(pid, SIGKILL);
        }
        closedir(proc);
        usleep(10000);
    }
    return false;
}

static int supervise(char **argv, char **env) {
    int exec_status[2], output[2];
    if (pipe2(exec_status, O_CLOEXEC) || pipe2(output, O_CLOEXEC) ||
        prctl(PR_SET_CHILD_SUBREAPER, 1, 0, 0, 0))
        fail("CHROOT_SPAWN_FAILED");
    signal(SIGPIPE, SIG_IGN);
    signal(SIGCHLD, SIG_DFL);
    // Poll the lifecycle and pipes together. No periodic wakeups when DSH is idle.
    sigset_t mask, previous;
    sigemptyset(&mask);
    sigaddset(&mask, SIGCHLD);
    sigaddset(&mask, SIGTERM);
    sigaddset(&mask, SIGHUP);
    sigaddset(&mask, SIGINT);
    if (sigprocmask(SIG_BLOCK, &mask, &previous)) fail("CHROOT_SPAWN_FAILED");
    int signals = signalfd(-1, &mask, SFD_CLOEXEC);
    if (signals < 0) fail("CHROOT_SPAWN_FAILED");
    pid_t parent = getpid();
    pid_t pid = fork();
    if (pid < 0) fail("CHROOT_SPAWN_FAILED");
    if (!pid) {
        signal(SIGPIPE, SIG_DFL);
        signal(SIGTERM, SIG_DFL);
        signal(SIGHUP, SIG_DFL);
        signal(SIGINT, SIG_DFL);
        close(exec_status[0]);
        close(output[0]);
        int nullfd = open("/dev/null", O_RDONLY | O_CLOEXEC);
        if (!sigprocmask(SIG_SETMASK, &previous, NULL) &&
            nullfd >= 0 && dup2(nullfd, STDIN_FILENO) >= 0 && dup2(output[1], STDOUT_FILENO) >= 0 &&
            setsid() >= 0 && !prctl(PR_SET_PDEATHSIG, SIGKILL, 0, 0, 0) && getppid() == parent)
            execve(argv[0], argv, env);
        int error = errno;
        ssize_t ignored = write(exec_status[1], &error, sizeof(error));
        (void)ignored;
        _exit(126);
    }
    close(exec_status[1]);
    close(output[1]);
    int error;
    ssize_t got = TEMP_FAILURE_RETRY(read(exec_status[0], &error, sizeof(error)));
    close(exec_status[0]);
    if (got != 0) {
        kill(pid, SIGKILL);
        waitpid(pid, NULL, 0);
        if (got == sizeof(error)) errno = error;
        fail("CHROOT_EXEC_FAILED");
    }
    dprintf(STDOUT_FILENO, "CHROOT_STARTED\n");
    struct pollfd events[] = {{STDIN_FILENO, POLLIN, 0}, {output[0], POLLIN, 0},
                              {peer, POLLIN, 0}, {signals, POLLIN, 0}};
    // Drain stdout through the handoff. A child can write immediately after exec.
    char data[16384];
    bool finished = false, stopping = false;
    int remaining = 0;
    while (!stopping) {
        int ready = TEMP_FAILURE_RETRY(poll(events, 4, finished ? 0 : -1));
        if (ready <= 0 || events[0].revents || events[2].revents) break;
        if (events[3].revents) {
            struct signalfd_siginfo sig;
            if (TEMP_FAILURE_RETRY(read(signals, &sig, sizeof(sig))) != sizeof(sig) ||
                sig.ssi_signo != SIGCHLD) break;
            if (!finished && leader_exited(pid)) {
                // A detached descendant may keep writing forever. Drain only the
                // bytes already in the pipe when the main process exited.
                finished = true;
                if (events[1].fd < 0 || ioctl(output[0], FIONREAD, &remaining) || !remaining) break;
            }
        }
        if (events[1].revents) {
            ssize_t n = TEMP_FAILURE_RETRY(read(output[0], data, sizeof(data)));
            if (n <= 0) events[1].fd = -1;
            for (ssize_t pos = 0; pos < n;) {
                ssize_t w = TEMP_FAILURE_RETRY(write(STDOUT_FILENO, data + pos, n - pos));
                if (w <= 0) { stopping = 1; break; }
                pos += w;
            }
            if (finished && (n <= 0 || (remaining -= (int)n) <= 0)) break;
        }
    }
    close(signals);
    close(output[0]);
    // Keep the leader unreaped through the last group signal to pin its PID.
    kill(-pid, SIGTERM);
    for (int i = 0; i < 100 && !ended(pid); ++i) usleep(10000);
    kill(-pid, SIGKILL);
    int status;
    if (TEMP_FAILURE_RETRY(waitpid(pid, &status, 0)) != pid || !reap_adopted()) return 125;
    return WIFEXITED(status) ? WEXITSTATUS(status) : 128 + WTERMSIG(status);
}

// Three little-endian uint32s (bytes, argc, envc), followed by NUL-delimited
// UTF-8 strings. Empty arguments are significant. No data reaches a root shell.
static int run_guest(void) {
    uint32_t header[3];
    char *args[MAX_FIELDS + 2];
    dprintf(STDOUT_FILENO, "CHROOT_READY\n");
    if (!read_full(0, header, sizeof(header))) return 125;
    uint32_t size = header[0], argc = header[1], envc = header[2];
    if (!size || size > MAX_FRAME || !argc || argc > MAX_FIELDS || envc > MAX_FIELDS - argc)
        fail("CHROOT_BAD_REQUEST");
    char *buffer = malloc(size);
    if (!buffer || !read_full(0, buffer, size)) fail("CHROOT_BAD_REQUEST");
    char *p = buffer, *end = buffer + size;
    for (uint32_t i = 0; i < argc + envc; i++) {
        char *zero = memchr(p, 0, end - p);
        if (!zero || (i >= argc && (!strchr(p, '=') || *p == '='))) fail("CHROOT_BAD_REQUEST");
        args[i + (i >= argc)] = p;
        p = zero + 1;
    }
    args[argc] = args[argc + 1 + envc] = NULL;
    bool web = !strcmp(args[0], "/usr/local/bin/node");
    if (p != end || (!web && strcmp(args[0], "/usr/bin/bash"))) fail("CHROOT_BAD_REQUEST");
    if (chdir(web ? "/root/projects" : "/root")) fail("CHROOT_PATH_INVALID");
    return supervise(args, args + argc + 1);
}

// For devices with only temporary adbd root, the app may wait briefly for
// the operator to run this exact installed executable for this UID and PID.
// No listener as root. The app sends only its three redirected pipe FDs.
static int rendezvous(pid_t pid, bool wait) {
    struct sockaddr_un addr = {.sun_family = AF_UNIX};
    int len = snprintf(addr.sun_path + 1, sizeof(addr.sun_path)-1, "dshm.chroot.%u.%d", app, pid);
    socklen_t size = offsetof(struct sockaddr_un, sun_path) + 1 + len;
    int fd = socket(AF_UNIX, SOCK_SEQPACKET | SOCK_CLOEXEC, 0);
    if (fd < 0) fail("CHROOT_PAIR_FAILED");
    if (wait) {
        if (bind(fd, (void *)&addr, size) || listen(fd, 1)) fail("CHROOT_PAIR_FAILED");
        struct pollfd p[] = {{fd, POLLIN, 0}, {STDIN_FILENO, POLLIN, 0}};
        if (poll(p, 2, 8000) <= 0 || p[1].revents || !(p[0].revents & POLLIN))
            fail("CHROOT_ROOT_REQUIRED");
        int listener = fd;
        fd = accept4(listener, NULL, NULL, SOCK_CLOEXEC);
        close(listener);
    } else if (connect(fd, (void *)&addr, size)) fail("CHROOT_PAIR_FAILED");
    struct ucred cred = {0};
    socklen_t count = sizeof(cred);
    if (getsockopt(fd, SOL_SOCKET, SO_PEERCRED, &cred, &count) || count != sizeof(cred) ||
        cred.uid != (wait ? 0 : app) || (!wait && cred.pid != pid)) fail("CHROOT_PAIR_FAILED");
    if (!wait) {
        char proc[64];
        struct stat own, client;
        snprintf(proc, sizeof(proc), "/proc/%d/exe", pid);
        if (stat(proc, &client) || stat("/proc/self/exe", &own) ||
            client.st_ino != own.st_ino || client.st_dev != own.st_dev)
            fail("CHROOT_PAIR_FAILED");
    }
    return fd;
}

static void pipes(int fd, bool send) {
    union { struct cmsghdr align; char bytes[CMSG_SPACE(sizeof(int)*3)]; } buf = {0};
    char tag = 'P';
    struct iovec io = {&tag, 1};
    struct msghdr msg = {.msg_iov=&io, .msg_iovlen=1, .msg_control=buf.bytes, .msg_controllen=sizeof(buf.bytes)};
    struct cmsghdr *c = CMSG_FIRSTHDR(&msg);
    if (send) {
        int fds[] = {0,1,2};
        c->cmsg_level = SOL_SOCKET;
        c->cmsg_type = SCM_RIGHTS;
        c->cmsg_len = CMSG_LEN(sizeof(fds));
        memcpy(CMSG_DATA(c), fds, sizeof(fds));
        if (sendmsg(fd, &msg, MSG_NOSIGNAL) != 1) fail("CHROOT_PAIR_FAILED");
    } else {
        int fds[3];
        if (recvmsg(fd, &msg, MSG_CMSG_CLOEXEC) != 1 || tag != 'P' ||
            (msg.msg_flags & (MSG_TRUNC | MSG_CTRUNC)) || CMSG_FIRSTHDR(&msg) != c ||
            c->cmsg_level != SOL_SOCKET || c->cmsg_type != SCM_RIGHTS ||
            c->cmsg_len != CMSG_LEN(sizeof(fds))) fail("CHROOT_PAIR_FAILED");
        memcpy(fds, CMSG_DATA(c), sizeof(fds));
        for (int i = 0; i < 3; i++) {
            struct stat st;
            if (fds[i] < 3 || fstat(fds[i], &st) || !S_ISFIFO(st.st_mode) ||
                dup2(fds[i], i) != i) fail("CHROOT_PAIR_FAILED");
            close(fds[i]);
        }
    }
}

int main(int argc, char **argv) {
    clearenv();
    if (argc == 2 && !strcmp(argv[1], "--await") && getuid() != 0 && getuid() == geteuid()) {
        app = getuid();
        int fd = rendezvous(getpid(), true);
        pipes(fd, true);
        unsigned char reply[64] = {0};
        ssize_t len = TEMP_FAILURE_RETRY(recv(fd, reply, sizeof(reply)-1, 0));
        if (len == 1) return reply[0];
        if (len > 7 && !memcmp(reply, "CHROOT_", 7)) {
            dprintf(STDOUT_FILENO, "%s", reply);
            return 125;
        }
        fail("CHROOT_PAIR_FAILED");
    }
    bool attach = argc == 5 && !strcmp(argv[1], "--attach");
    if (!attach && (argc != 4 || strcmp(argv[1], "--run"))) fail("CHROOT_BAD_REQUEST");
    if (getuid() || geteuid()) fail("CHROOT_ROOT_DENIED");
    app = number(argv[2]);
    check_package(argv[3]);
    if (attach) peer = rendezvous(number(argv[4]), false);
    enter(argv[3]);
    drop();
    if (attach) pipes(peer, false);
    unsigned char code = run_guest();
    if (attach) {
        ssize_t ignored = send(peer, &code, 1, MSG_NOSIGNAL);
        (void)ignored;
    }
    return code;
}
