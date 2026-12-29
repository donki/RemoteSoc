// RemoteSocRelay — reenviador de tráfico de sesión para RemoteSoc.
//
// Servidor TCP puro y sin estado de negocio: empareja las dos conexiones que presentan el
// mismo token de 16 bytes (emitido por RemoteSocServer) y reenvía los bytes en ambos sentidos.
// No interpreta el contenido de la sesión (que va cifrado extremo a extremo entre clientes).
//
// Handshake (debe coincidir con RemoteSoc.Protocol/RelayProtocol.cs):
//   [0..3] "RSOC"  [4] version=1  [5] role(0/1)  [6..21] token(16)
//
// Uso:  RemoteSocRelay.exe [puerto]      (por defecto 21117)
//
// Lo mismo a mano que como servicio de Windows ("RemoteSocRelay"): si lo lanza el Administrador de
// servicios, le contesta; si no, corre en la consola.
//
// Compilar (desde un entorno con vcvars64 cargado):
//   cl /EHsc /O2 /std:c++17 relay.cpp ws2_32.lib /Fe:RemoteSocRelay.exe

#define WIN32_LEAN_AND_MEAN
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <atomic>
#include <chrono>
#include <cstdint>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <map>
#include <memory>
#include <mutex>
#include <string>
#include <thread>

#pragma comment(lib, "ws2_32.lib")
#pragma comment(lib, "advapi32.lib")

namespace {

constexpr uint8_t kMagic[4]   = {'R', 'S', 'O', 'C'};
constexpr uint8_t kVersion    = 1;
constexpr int     kTokenSize  = 16;
constexpr int     kHandshake  = 4 + 1 + 1 + kTokenSize; // 22
constexpr int     kDefaultPort = 21117;
constexpr DWORD   kHandshakeTimeoutMs = 10 * 1000; // quien conecta y no se presenta, fuera
constexpr ULONGLONG kWaitTimeoutMs = 60 * 1000;    // quien se queda sin pareja, fuera
constexpr size_t  kMaxWaiting = 200;
constexpr int     kMaxHandshaking = 200;

constexpr size_t  kMaxLogBytes = 10 * 1024 * 1024; // 10 MB por fichero
constexpr int     kMaxLogFiles = 10;               // máximo 10 ficheros por log

// --- Logging rotativo (10 MB x 10 ficheros) ---
//
// Un fichero base "<nombre>.log" y hasta 9 rotados "<nombre>.log.1".."<nombre>.log.9".
// Al superar el tamaño, se desplazan (.9 se borra) y se abre uno nuevo. Thread-safe.
class RollingLog {
public:
    RollingLog(std::string base, size_t maxBytes, int maxFiles)
        : base_(std::move(base)), maxBytes_(maxBytes), maxFiles_(maxFiles) {
        std::error_code ec;
        size_ = std::filesystem::exists(base_, ec) ? (size_t)std::filesystem::file_size(base_, ec) : 0;
        out_.open(base_, std::ios::app | std::ios::binary);
    }

    void line(const std::string& msg) {
        std::lock_guard<std::mutex> lk(mu_);
        if (!out_.is_open()) return;
        std::string s = stamp() + " " + msg + "\n";
        if (size_ + s.size() > maxBytes_ && size_ > 0) roll();
        out_.write(s.data(), (std::streamsize)s.size());
        out_.flush();
        size_ += s.size();
    }

private:
    void roll() {
        out_.close();
        std::error_code ec;
        std::filesystem::remove(base_ + "." + std::to_string(maxFiles_ - 1), ec);
        for (int i = maxFiles_ - 2; i >= 1; --i)
            std::filesystem::rename(base_ + "." + std::to_string(i),
                                    base_ + "." + std::to_string(i + 1), ec);
        std::filesystem::rename(base_, base_ + ".1", ec);
        out_.open(base_, std::ios::trunc | std::ios::binary);
        size_ = 0;
    }

    static std::string stamp() {
        SYSTEMTIME st; GetLocalTime(&st);
        char buf[32];
        snprintf(buf, sizeof(buf), "%04d-%02d-%02d %02d:%02d:%02d.%03d",
                 st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond, st.wMilliseconds);
        return buf;
    }

    std::string   base_;
    size_t        maxBytes_;
    int           maxFiles_;
    std::ofstream out_;
    size_t        size_ = 0;
    std::mutex    mu_;
};

std::filesystem::path g_logDir;            // carpeta logs\ junto al exe
std::unique_ptr<RollingLog> g_log;         // log general del relay
std::atomic<uint64_t> g_pairCounter{0};    // desempata ficheros por par

void logMain(const std::string& msg) { if (g_log) g_log->line(msg); }

// Dirección "ip:puerto" del extremo remoto de un socket (para el log).
std::string peerName(SOCKET s) {
    sockaddr_in addr{};
    int len = sizeof(addr);
    if (getpeername(s, reinterpret_cast<sockaddr*>(&addr), &len) != 0) return "?:?";
    char ip[INET_ADDRSTRLEN] = {0};
    inet_ntop(AF_INET, &addr.sin_addr, ip, sizeof(ip));
    return std::string(ip) + ":" + std::to_string(ntohs(addr.sin_port));
}

// token (hex) -> socket que espera pareja y desde cuándo
struct Waiting { SOCKET sock; ULONGLONG since; };
std::map<std::string, Waiting> g_waiting;
std::mutex                     g_mutex;
std::atomic<int>               g_handshaking{0};

// Cierra a los que llevan demasiado esperando (llamar con g_mutex tomado).
void dropStale() {
    ULONGLONG now = GetTickCount64();
    for (auto it = g_waiting.begin(); it != g_waiting.end();) {
        if (now - it->second.since > kWaitTimeoutMs) {
            closesocket(it->second.sock);
            it = g_waiting.erase(it);
        } else ++it;
    }
}

std::string toHex(const uint8_t* p, int n) {
    static const char* d = "0123456789abcdef";
    std::string s;
    s.reserve(n * 2);
    for (int i = 0; i < n; ++i) {
        s.push_back(d[p[i] >> 4]);
        s.push_back(d[p[i] & 0xF]);
    }
    return s;
}

// Lee exactamente n bytes o falla.
bool recvAll(SOCKET s, uint8_t* buf, int n) {
    int got = 0;
    while (got < n) {
        int r = recv(s, reinterpret_cast<char*>(buf) + got, n - got, 0);
        if (r <= 0) return false;
        got += r;
    }
    return true;
}

// Une dos sockets emparejados: un hilo por sentido. El primer sentido en terminar derriba
// ambos sockets (shutdown) para desbloquear el contrario; el cierre final es único.
// `plog` (puede ser null) registra el detalle del tráfico de ESTE par.
void bridge(SOCKET a, SOCKET b, RollingLog* plog) {
    auto guard = std::make_shared<std::atomic<int>>(0);
    auto half = [guard, plog](SOCKET src, SOCKET dst, const char* dir) {
        char buf[65536];
        uint64_t total = 0;
        for (;;) {
            int r = recv(src, buf, sizeof(buf), 0);
            if (r <= 0) break;
            int sent = 0;
            while (sent < r) {
                int w = send(dst, buf + sent, r - sent, 0);
                if (w <= 0) { r = -1; break; }
                sent += w;
            }
            if (r < 0) {
                if (plog) plog->line(std::string(dir) + " error de envio tras " + std::to_string(total) + " bytes");
                break;
            }
            total += (uint64_t)r; // sin traza por trozo: escribir en disco cada uno frenaba la sesión
        }
        if (plog) plog->line(std::string(dir) + " sentido cerrado, total " + std::to_string(total) + " bytes");
        // El primero en terminar derriba ambos sockets.
        if (guard->fetch_add(1) == 0) {
            shutdown(src, SD_BOTH);
            shutdown(dst, SD_BOTH);
        }
    };
    std::thread t1(half, a, b, "A->B");
    std::thread t2(half, b, a, "B->A");
    t1.join();
    t2.join();
    closesocket(a);
    closesocket(b);
    if (plog) plog->line("par cerrado");
}

void handleConnection(SOCKET sock) {
    std::string who = peerName(sock);
    uint8_t hs[kHandshake];
    DWORD timeout = kHandshakeTimeoutMs;
    setsockopt(sock, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<const char*>(&timeout), sizeof(timeout));
    // Sin Nagle: los eventos de ratón y teclado son pequeños y tienen que salir ya.
    BOOL yes = TRUE;
    setsockopt(sock, IPPROTO_TCP, TCP_NODELAY, reinterpret_cast<const char*>(&yes), sizeof(yes));
    setsockopt(sock, SOL_SOCKET, SO_KEEPALIVE, reinterpret_cast<const char*>(&yes), sizeof(yes));
    bool complete = recvAll(sock, hs, kHandshake);
    --g_handshaking;
    if (!complete) {
        logMain("handshake incompleto desde " + who + ", descartado");
        closesocket(sock); return;
    }
    if (memcmp(hs, kMagic, 4) != 0 || hs[4] != kVersion) {
        logMain("handshake invalido desde " + who + ", descartado");
        closesocket(sock); return;
    }

    timeout = 0; // ya presentado: una sesión quieta es normal
    setsockopt(sock, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<const char*>(&timeout), sizeof(timeout));

    std::string token = toHex(hs + 6, kTokenSize);

    SOCKET peer = INVALID_SOCKET;
    {
        std::lock_guard<std::mutex> lk(g_mutex);
        dropStale();
        auto it = g_waiting.find(token);
        if (it == g_waiting.end()) {
            if (g_waiting.size() >= kMaxWaiting) {
                logMain("demasiados esperando pareja, " + who + " descartado");
                closesocket(sock); return;
            }
            // Primer extremo: queda aparcado esperando pareja.
            g_waiting[token] = {sock, GetTickCount64()};
            logMain("token " + token.substr(0, 8) + ": primer extremo " + who + " esperando pareja");
            return; // este hilo termina; el socket vive en el mapa
        }
        peer = it->second.sock;
        g_waiting.erase(it);
    }

    // Segundo extremo: emparejar y reenviar. Un fichero de log propio para este par.
    std::string peerWho = peerName(peer);
    uint64_t pairId = g_pairCounter.fetch_add(1);
    logMain("token " + token.substr(0, 8) + ": emparejado " + peerWho + " (A) <-> " + who + " (B), par #" +
            std::to_string(pairId));

    std::unique_ptr<RollingLog> plog;
    try {
        auto path = (g_logDir / ("par_" + token.substr(0, 8) + ".log")).string();
        plog = std::make_unique<RollingLog>(path, kMaxLogBytes, kMaxLogFiles);
        plog->line("=== par #" + std::to_string(pairId) + " token " + token.substr(0, 8) +
                   " : A=" + peerWho + " B=" + who + " ===");
    } catch (...) { plog.reset(); }

    bridge(peer, sock, plog.get());
    logMain("token " + token.substr(0, 8) + ": par #" + std::to_string(pairId) + " finalizado");
}

} // namespace

// Carpeta logs\ junto al ejecutable (no al CWD, para que funcione como servicio).
std::filesystem::path exeLogDir() {
    char path[MAX_PATH] = {0};
    DWORD n = GetModuleFileNameA(nullptr, path, MAX_PATH);
    std::filesystem::path exe = (n > 0) ? std::filesystem::path(path) : std::filesystem::path(".");
    return exe.parent_path() / "logs";
}

// Los logs de sesiones de hace más de siete días se borran al arrancar.
void purgeOldLogs() {
    std::error_code ec;
    auto limit = std::filesystem::file_time_type::clock::now() - std::chrono::hours(24 * 7);
    for (const auto& f : std::filesystem::directory_iterator(g_logDir, ec)) {
        std::error_code fec;
        if (f.path().filename().string().rfind("par_", 0) == 0 && f.last_write_time(fec) < limit && !fec)
            std::filesystem::remove(f.path(), fec);
    }
}

int run(int port, void (*onListening)()) {

    // Logging: carpeta logs\ junto al exe y log general rotativo.
    std::error_code ec;
    g_logDir = exeLogDir();
    std::filesystem::create_directories(g_logDir, ec);
    purgeOldLogs();
    g_log = std::make_unique<RollingLog>((g_logDir / "RemoteSocRelay.log").string(), kMaxLogBytes, kMaxLogFiles);
    logMain("=== RemoteSocRelay arrancando, puerto " + std::to_string(port) + " ===");

    WSADATA wsa;
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) {
        fprintf(stderr, "RemoteSocRelay: WSAStartup fallo\n");
        logMain("WSAStartup fallo");
        return 1;
    }

    SOCKET listenSock = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (listenSock == INVALID_SOCKET) { fprintf(stderr, "RemoteSocRelay: socket fallo\n"); return 1; }

    // SIN SO_REUSEADDR a propósito: en Windows permitiría que una segunda instancia se
    // enlazara al mismo puerto y robara parte de las conexiones (los dos extremos de una
    // sesión acabarían en relays distintos y no se emparejarían). Sin él, una segunda
    // instancia falla al bind y sale, evitando ese reparto.
    sockaddr_in addr{};
    addr.sin_family = AF_INET;
    addr.sin_addr.s_addr = INADDR_ANY;
    addr.sin_port = htons(static_cast<u_short>(port));

    if (bind(listenSock, reinterpret_cast<sockaddr*>(&addr), sizeof(addr)) == SOCKET_ERROR) {
        fprintf(stderr, "RemoteSocRelay: bind fallo en puerto %d (%d)\n", port, WSAGetLastError());
        logMain("bind fallo en puerto " + std::to_string(port) + " (" + std::to_string(WSAGetLastError()) + ")");
        return 1;
    }
    if (listen(listenSock, SOMAXCONN) == SOCKET_ERROR) {
        fprintf(stderr, "RemoteSocRelay: listen fallo\n");
        logMain("listen fallo");
        return 1;
    }

    fprintf(stderr, "RemoteSocRelay escuchando en TCP %d\n", port);
    fflush(stderr);
    logMain("escuchando en TCP " + std::to_string(port));
    if (onListening) onListening();

    for (;;) {
        SOCKET client = accept(listenSock, nullptr, nullptr);
        if (client == INVALID_SOCKET) continue;
        if (g_handshaking >= kMaxHandshaking) { closesocket(client); continue; }
        ++g_handshaking;
        std::thread(handleConnection, client).detach();
    }
}

// --- Servicio de Windows ---

namespace {
wchar_t g_serviceName[] = L"RemoteSocRelay";
int g_port = kDefaultPort;
SERVICE_STATUS_HANDLE g_statusHandle = nullptr;

void report(DWORD state, DWORD exitCode = NO_ERROR) {
    SERVICE_STATUS s{};
    s.dwServiceType = SERVICE_WIN32_OWN_PROCESS;
    s.dwCurrentState = state;
    s.dwControlsAccepted = state == SERVICE_RUNNING ? SERVICE_ACCEPT_STOP | SERVICE_ACCEPT_SHUTDOWN : 0;
    s.dwWin32ExitCode = exitCode;
    s.dwWaitHint = state == SERVICE_START_PENDING ? 10000 : 0;
    SetServiceStatus(g_statusHandle, &s);
}

// Al parar no hay nada que guardar: se avisa a Windows y se termina el proceso.
void WINAPI onControl(DWORD control) {
    if (control != SERVICE_CONTROL_STOP && control != SERVICE_CONTROL_SHUTDOWN) return;
    logMain("servicio detenido por Windows");
    report(SERVICE_STOPPED);
    ExitProcess(0);
}

void WINAPI serviceMain(DWORD, LPWSTR*) {
    g_statusHandle = RegisterServiceCtrlHandlerW(g_serviceName, onControl);
    report(SERVICE_START_PENDING);
    run(g_port, [] { report(SERVICE_RUNNING); });
    report(SERVICE_STOPPED, ERROR_SERVICE_SPECIFIC_ERROR);   // run solo vuelve si no pudo escuchar
}
} // namespace

int main(int argc, char** argv) {
    if (argc > 1) g_port = atoi(argv[1]);
    SERVICE_TABLE_ENTRYW table[] = {{g_serviceName, serviceMain}, {nullptr, nullptr}};
    if (StartServiceCtrlDispatcherW(table)) return 0;
    return run(g_port, nullptr);   // no lo ha lanzado Windows como servicio
}
