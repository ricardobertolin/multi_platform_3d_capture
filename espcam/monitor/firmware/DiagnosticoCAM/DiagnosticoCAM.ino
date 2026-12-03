// Pinagem: ESP32-CAM AI Thinker (ESP32 clássico), câmera OV2640.
// Arduino-ESP32 3.x. Não use esta pinagem para ESP32-S3 ou outras placas.
#include <Arduino.h>
#include <WiFi.h>
#include <WebServer.h>
#include <Preferences.h>
#include <ESPmDNS.h>
#include <esp_camera.h>
#include <esp_system.h>
#include <esp_heap_caps.h>

WebServer server(80);
Preferences prefs;
String deviceName;
bool configMode = false;
esp_err_t cameraResult = ESP_FAIL;
uint32_t captures = 0;
uint32_t restartAt = 0;
const char *FIRMWARE_VERSION = "3-qvga-dram";

void bootStep(const char *message) {
  Serial.printf("[BOOT] %s | heap interno: %u\n", message,
                unsigned(heap_caps_get_free_size(MALLOC_CAP_INTERNAL | MALLOC_CAP_8BIT)));
  Serial.flush();
  delay(10);
}

const char CONFIG_HTML[] PROGMEM = R"HTML(
<!doctype html><html lang="pt-BR"><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>Configurar ESP32-CAM</title>
<style>body{font:18px system-ui;max-width:540px;margin:40px auto;padding:20px;background:#101826;color:#edf4ff}input,button{box-sizing:border-box;width:100%;padding:12px;margin:8px 0}a{color:#77e1ac}</style>
<h1>ESP32-CAM · Configuração</h1>
<p>Informe o Wi-Fi de <b>2,4 GHz</b> do roteador ao qual o PC está conectado por cabo.</p>
<form method="post" action="/configure">
<label>Nome da rede (SSID)<input name="ssid" maxlength="32" required autocomplete="off"></label>
<label>Senha do Wi-Fi<input name="password" type="password" maxlength="63" autocomplete="new-password"></label>
<button>Salvar e reiniciar</button></form>
<p>Depois, volte à rede normal do PC e use Buscar na rede no monitor.</p>
<p><a href="/capture">Testar fotografia</a> · <a href="/status">Diagnóstico da placa</a></p>
</html>)HTML";

const char VIEW_HTML[] PROGMEM = R"HTML(
<!doctype html><html lang="pt-BR"><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>ESP32-CAM · Teste</title>
<style>body{font:18px system-ui;margin:30px;background:#101826;color:#edf4ff}img{display:block;max-width:100%;margin-top:20px}a{color:#77e1ac}</style>
<h1>ESP32-CAM · Teste de imagem</h1><p id="state">Solicitando imagem…</p>
<a href="/status">Diagnóstico da placa</a><img id="image" alt="Imagem da câmera">
<script>const image=document.getElementById('image'),state=document.getElementById('state');
function next(){image.src='/capture?t='+Date.now()}
image.onload=()=>{state.textContent='Imagem recebida às '+new Date().toLocaleTimeString();setTimeout(next,500)};
image.onerror=()=>{state.textContent='Falha ao receber imagem; confira /status';setTimeout(next,2000)};next();</script>
</html>)HTML";

void initCamera() {
  pinMode(4, OUTPUT);
  digitalWrite(4, LOW); // Flash desligado durante o teste simultâneo.
  camera_config_t c = {};
  c.ledc_channel = LEDC_CHANNEL_0;
  c.ledc_timer = LEDC_TIMER_0;
  c.pin_d0 = 5; c.pin_d1 = 18; c.pin_d2 = 19; c.pin_d3 = 21;
  c.pin_d4 = 36; c.pin_d5 = 39; c.pin_d6 = 34; c.pin_d7 = 35;
  c.pin_xclk = 0; c.pin_pclk = 22; c.pin_vsync = 25; c.pin_href = 23;
  c.pin_sccb_sda = 26; c.pin_sccb_scl = 27;
  c.pin_pwdn = 32; c.pin_reset = -1;
  // Perfil de diagnóstico: sem captura contínua em PSRAM.
  c.xclk_freq_hz = 10000000;
  c.pixel_format = PIXFORMAT_JPEG;
  c.frame_size = FRAMESIZE_QVGA;
  c.jpeg_quality = 18;
  c.fb_count = 1;
  c.fb_location = CAMERA_FB_IN_DRAM;
  c.grab_mode = CAMERA_GRAB_WHEN_EMPTY;
  cameraResult = esp_camera_init(&c);
  Serial.printf("Camera init: 0x%x | PSRAM: %s\n", cameraResult, psramFound() ? "sim" : "nao");
}

void capture() {
  if (cameraResult != ESP_OK) {
    server.send(503, "text/plain", "Camera nao inicializada. Consulte /status e o monitor serial.");
    return;
  }
  camera_fb_t *frame = esp_camera_fb_get();
  if (!frame) {
    server.send(503, "text/plain", "Falha ao capturar imagem.");
    return;
  }
  server.sendHeader("Cache-Control", "no-store");
  server.setContentLength(frame->len);
  server.send(200, "image/jpeg", "");
  auto client = server.client();
  size_t sent = 0;
  uint32_t started = millis();
  while (sent < frame->len && client.connected() && millis() - started < 3000) {
    size_t n = client.write(frame->buf + sent, min(size_t(1460), frame->len - sent));
    sent += n;
    if (n == 0) { delay(1); }
  }
  if (sent == frame->len) { captures++; }
  else { client.stop(); }
  esp_camera_fb_return(frame);
}

void status() {
  String json = "{\"device\":\"" + deviceName + "\",\"camera_ok\":";
  json += cameraResult == ESP_OK ? "true" : "false";
  json += ",\"camera_error\":" + String(uint32_t(cameraResult));
  json += ",\"psram\":"; json += psramFound() ? "true" : "false";
  json += ",\"uptime_seconds\":" + String(millis() / 1000);
  json += ",\"free_heap\":" + String(ESP.getFreeHeap());
  json += ",\"reset_reason\":" + String(uint32_t(esp_reset_reason()));
  json += ",\"captures\":" + String(captures);
  json += ",\"firmware\":\"" + String(FIRMWARE_VERSION) + "\"";
  json += ",\"frame_size\":\"320x240\",\"frame_buffer\":\"DRAM\",\"xclk_hz\":10000000";
  json += ",\"heap_strategy\":\"internal_preferred\"";
  json += ",\"wifi_connected\":"; json += WiFi.status() == WL_CONNECTED ? "true" : "false";
  json += ",\"rssi\":" + String(WiFi.RSSI());
  json += ",\"ip\":\"" + (configMode ? WiFi.softAPIP().toString() : WiFi.localIP().toString()) + "\"}";
  server.sendHeader("Cache-Control", "no-store");
  server.send(200, "application/json", json);
}

void configureWiFi() {
  if (!configMode) { server.send(403, "text/plain", "Configuracao permitida apenas no modo AP."); return; }
  String ssid = server.arg("ssid"), password = server.arg("password");
  // SSID pode conter espaços no início/fim; preserve os bytes recebidos.
  if (ssid.length() == 0 || ssid.length() > 32 || password.length() > 63 ||
      (password.length() > 0 && password.length() < 8)) {
    server.send(400, "text/plain", "SSID: 1 a 32 bytes; senha: 8 a 63 bytes, ou vazia para rede aberta.");
    return;
  }
  if (!prefs.begin("cam-wifi", false)) {
    server.send(500, "text/plain", "Falha ao abrir memoria de configuracao."); return;
  }
  bool saved = prefs.putString("ssid", ssid) == ssid.length();
  saved = prefs.putString("pass", password) == password.length() && saved;
  prefs.end();
  if (!saved) { server.send(500, "text/plain", "Falha ao salvar Wi-Fi."); return; }
  server.send(200, "text/plain; charset=utf-8", "Configuracao salva. A placa vai reiniciar. Volte a rede normal e busque a camera no monitor. Se nao conectar, a rede ESPCAM-SETUP reaparecera apos 20 segundos.");
  restartAt = millis() + 1000;
}

void setup() {
  Serial.begin(115200);
  delay(500);
  // Evite alocações automáticas na PSRAM durante a partida da rede.
  // O framebuffer da câmera já usa DRAM; os watchdogs continuam habilitados.
  heap_caps_malloc_extmem_enable(SIZE_MAX);
  bootStep("inicio; alocacoes preferem RAM interna");
  uint64_t chip = ESP.getEfuseMac();
  char suffix[13];
  snprintf(suffix, sizeof(suffix), "%04x%08x", uint16_t(chip >> 32), uint32_t(chip));
  deviceName = "espcam-" + String(suffix);
  Serial.printf("\nDispositivo: %s | Reset: %d\n", deviceName.c_str(), int(esp_reset_reason()));
  String ssid, password;
  bootStep("lendo configuracao Wi-Fi");
  if (prefs.begin("cam-wifi", true)) {
    ssid = prefs.getString("ssid", ""); password = prefs.getString("pass", ""); prefs.end();
  }
  bootStep("configuracao lida; definindo hostname");
  WiFi.setHostname(deviceName.c_str());
  if (ssid.length()) {
    bootStep("iniciando STA com rede salva");
    WiFi.mode(WIFI_STA);
    bootStep("STA iniciado; conectando");
    WiFi.begin(ssid.c_str(), password.c_str());
    uint32_t started = millis();
    while (WiFi.status() != WL_CONNECTED && millis() - started < 20000) { delay(250); }
  }
  if (WiFi.status() == WL_CONNECTED) {
    WiFi.setAutoReconnect(true);
    WiFi.setSleep(false);
    if (MDNS.begin(deviceName.c_str())) { MDNS.addService("http", "tcp", 80); }
    Serial.printf("Pronta: http://%s/ | http://%s.local/\n", WiFi.localIP().toString().c_str(), deviceName.c_str());
  } else {
    configMode = true;
    // Sem credenciais, inicie AP diretamente; não ligue STA para logo desligá-lo.
    if (ssid.length()) { WiFi.disconnect(); }
    bootStep("iniciando AP de configuracao");
    WiFi.mode(WIFI_AP);
    bootStep("modo AP iniciado; configurando rede");
    String apName = "ESPCAM-SETUP-" + String(suffix);
    if (!WiFi.softAP(apName.c_str(), "esp32cam123")) { Serial.println("Falha ao iniciar AP"); }
    Serial.printf("Configurar: WiFi %s | senha esp32cam123 | http://%s/\n", apName.c_str(), WiFi.softAPIP().toString().c_str());
  }
  // Inicie a rede antes da câmera para não disputar a inicialização do Wi-Fi
  // com as interrupções da captura. Um erro da câmera não impede /status.
  bootStep("iniciando camera");
  initCamera();
  server.on("/", HTTP_GET, []() { server.send_P(200, "text/html; charset=utf-8", configMode ? CONFIG_HTML : VIEW_HTML); });
  server.on("/capture", HTTP_GET, capture);
  server.on("/status", HTTP_GET, status);
  server.on("/configure", HTTP_POST, configureWiFi);
  server.onNotFound([]() { server.send(404, "text/plain", "Use /capture ou /status."); });
  server.begin();
  bootStep("servidor pronto");
}

void loop() {
  server.handleClient();
  if (restartAt && int32_t(millis() - restartAt) >= 0) { ESP.restart(); }
  delay(2);
}
