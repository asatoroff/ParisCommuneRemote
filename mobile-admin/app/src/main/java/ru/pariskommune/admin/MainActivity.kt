package ru.pariskommune.admin

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.rememberCoroutineScope
import kotlinx.coroutines.launch
import ru.pariskommune.admin.net.ControllerApi
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import ru.pariskommune.admin.data.Device
import ru.pariskommune.admin.data.DeviceState
import ru.pariskommune.admin.data.PairingTicket
import ru.pariskommune.admin.data.SecureTicketStore

private val Bg = Color(0xFF10151D)
private val Panel = Color(0xFF1A2430)
private val Accent = Color(0xFF67D5B5)

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContent { MaterialTheme(colorScheme = darkColorScheme(primary = Accent, background = Bg, surface = Panel)) { AdminApp() } }
    }
}

@Composable
private fun AdminApp() {
    val devices = remember { mutableStateListOf(
        Device("demo-01", "Управляющий ПК", "127.0.0.1", "Windows 11", DeviceState.UNKNOWN, note = "Демо-запись"),
        Device("demo-02", "Файловый сервер", "192.168.1.10", "Windows Server", DeviceState.UNKNOWN, note = "Добавьте адрес и выполните защищённое сопряжение")
    ) }
    var page by remember { mutableStateOf("Обзор") }
    var selected by remember { mutableStateOf<Device?>(null) }
    var showAdd by remember { mutableStateOf(false) }
    var name by remember { mutableStateOf("") }
    var address by remember { mutableStateOf("") }
    var feedback by remember { mutableStateOf("Мобильный интерфейс · защищённое сопряжение готовится") }
    var showPair by remember { mutableStateOf(false) }
    var ticketJson by remember { mutableStateOf("") }
    var pairError by remember { mutableStateOf<String?>(null) }
    var controllerUrl by remember { mutableStateOf("https://") }
    var controllerToken by remember { mutableStateOf("") }
    var controllerStatus by remember { mutableStateOf("Не подключено") }
    val scope = rememberCoroutineScope()

    Scaffold(containerColor = Bg, bottomBar = {
        NavigationBar(containerColor = Panel) {
            listOf("Обзор" to Icons.Default.Dashboard, "Устройства" to Icons.Default.Computer, "Алекс" to Icons.Default.Chat, "События" to Icons.Default.Notifications, "Настройки" to Icons.Default.Settings).forEach { (label, icon) ->
                NavigationBarItem(selected = page == label, onClick = { page = label; selected = null }, icon = { Icon(icon, null) }, label = { Text(label) })
            }
        }
    }) { padding ->
        Column(Modifier.fillMaxSize().background(Bg).padding(padding).padding(18.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Text("ПАРИЖСКАЯ КОММУНА", color = Accent, style = MaterialTheme.typography.labelMedium, fontWeight = FontWeight.Bold)
                    Text(if (selected != null) selected!!.name else page, style = MaterialTheme.typography.headlineMedium, fontWeight = FontWeight.Bold)
                }
                IconButton(onClick = { feedback = "Синхронизация пока отключена: транспорт ещё не подключён" }) { Icon(Icons.Default.Refresh, contentDescription = "Обновить") }
            }
            Spacer(Modifier.height(16.dp))
            when {
                selected != null -> DeviceDetails(selected!!, onBack = { selected = null }, onAction = { feedback = it })
                page == "Обзор" -> {
                    Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                        SummaryCard("Устройства", devices.size.toString(), Modifier.weight(1f))
                        SummaryCard("На связи", "—", Modifier.weight(1f))
                        SummaryCard("Тревоги", "—", Modifier.weight(1f))
                    }
                    Spacer(Modifier.height(18.dp))
                    Text("Быстрый доступ", style = MaterialTheme.typography.titleMedium)
                    Spacer(Modifier.height(8.dp))
                    ActionTile("Добавить устройство", "Защищённое сопряжение по QR-билету", Icons.Default.Add) { showPair = true }
                    ActionTile("Проверить безопасность", "Сопряжение, сертификаты, доступы", Icons.Default.Security) { feedback = "Проверка будет доступна после подключения защищённого API" }
                    Spacer(Modifier.height(16.dp))
                    Text("Последние устройства", style = MaterialTheme.typography.titleMedium)
                    DeviceList(devices, onSelect = { selected = it })
                }
                page == "Устройства" -> {
                    Row(verticalAlignment = Alignment.CenterVertically) { Text("Мои устройства", Modifier.weight(1f), style = MaterialTheme.typography.titleMedium); FilledTonalButton(onClick = { showPair = true }) { Icon(Icons.Default.Add, null); Text("Сопрячь") } }
                    DeviceList(devices, onSelect = { selected = it })
                }
                page == "Алекс" -> AlexChatPage()
                page == "События" -> EmptyState("Журнал событий", "Здесь появятся подключения, резервное копирование и предупреждения после интеграции с серверной частью.", Icons.Default.EventNote)
                else -> {
                    Text("Управляющий компьютер", style = MaterialTheme.typography.titleMedium)
                    Text("Телефон подключается только к центральному управляющему компьютеру. Он получает от него сведения об управляемых ПК и передаёт ему команды.", color = Color.LightGray, style = MaterialTheme.typography.bodySmall)
                    Spacer(Modifier.height(12.dp))
                    OutlinedTextField(value = controllerUrl, onValueChange = { controllerUrl = it }, modifier = Modifier.fillMaxWidth(), label = { Text("HTTPS-адрес контроллера") }, singleLine = true)
                    OutlinedTextField(value = controllerToken, onValueChange = { controllerToken = it }, modifier = Modifier.fillMaxWidth(), label = { Text("Токен мобильного доступа") }, singleLine = true)
                    Spacer(Modifier.height(8.dp))
                    Button(onClick = {
                        controllerStatus = "Подключение..."
                        scope.launch {
                            try {
                                val result = ControllerApi(controllerUrl, controllerToken).overview()
                                controllerStatus = "Подключено к ${result.controllerName}: ${result.connectedDevices} из ${result.totalDevices} устройств на связи"
                                feedback = "Данные получены от управляющего компьютера"
                            } catch (e: Exception) { controllerStatus = "Ошибка: ${e.message ?: "не удалось подключиться"}" }
                        }
                    }, modifier = Modifier.fillMaxWidth()) { Icon(Icons.Default.Link, null); Text("Подключиться к управляющему ПК") }
                    Text(controllerStatus, color = if (controllerStatus.startsWith("Подключено")) Accent else Color(0xFFFFC56D), style = MaterialTheme.typography.bodySmall)
                    Spacer(Modifier.height(12.dp))
                    EmptyState("Единая точка управления", "LAN: адрес контроллера в локальной сети. Интернет: публичное DNS-имя контроллера через защищённый Relay/шлюз. Сертификат должен быть доверенным Android.", Icons.Default.Security)
                }
            }
            Spacer(Modifier.weight(1f))
            Text(feedback, color = Color(0xFF9AA9B8), style = MaterialTheme.typography.labelSmall)
        }
    }
    if (showPair) AlertDialog(
        onDismissRequest = { showPair = false; pairError = null },
        title = { Text("Защищённое сопряжение") },
        text = { Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text("Вставьте содержимое QR-билета, показанного на Windows Host. Билет одноразовый и действует не более 10 минут.", style = MaterialTheme.typography.bodySmall)
            OutlinedTextField(value = ticketJson, onValueChange = { ticketJson = it; pairError = null }, label = { Text("JSON QR-билета") }, minLines = 4)
            pairError?.let { Text(it, color = MaterialTheme.colorScheme.error, style = MaterialTheme.typography.bodySmall) }
            Text("Сохраняется только проверенная информация о сервере. Пароль и секрет Relay в приложении не хранятся.", color = Color.LightGray, style = MaterialTheme.typography.bodySmall)
        } },
        confirmButton = { TextButton(onClick = {
            try {
                val ticket = PairingTicket.parse(ticketJson)
                val error = ticket.validate()
                if (error != null) pairError = error else {
                    SecureTicketStore(this@MainActivity).save(ticket)
                    devices.removeAll { it.id == ticket.deviceId }
                    devices.add(Device(ticket.deviceId, ticket.displayName, ticket.lanEndpoint, "Windows", DeviceState.UNKNOWN, note = "Билет принят; требуется подтверждение на сервере"))
                    ticketJson = ""; showPair = false; page = "Устройства"; feedback = "Билет сохранён в Android Keystore; ожидается подтверждение владельца сервера"
                }
            } catch (e: Exception) { pairError = "Не удалось прочитать билет: ${e.message ?: "проверьте JSON"}" }
        }) { Text("Проверить и сохранить") } },
        dismissButton = { TextButton(onClick = { showPair = false; pairError = null }) { Text("Отмена") } }
    )

    if (showAdd) AlertDialog(
        onDismissRequest = { showAdd = false },
        title = { Text("Добавить устройство") },
        text = { Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedTextField(value = name, onValueChange = { name = it }, label = { Text("Название") }, singleLine = true)
            OutlinedTextField(value = address, onValueChange = { address = it }, label = { Text("IP или DNS-имя") }, singleLine = true)
            Text("Добавление сохранит запись локально. Подключение станет доступно после защищённого pairing.", style = MaterialTheme.typography.bodySmall, color = Color.Gray)
        } },
        confirmButton = { TextButton(onClick = {
            if (name.isNotBlank() && address.isNotBlank()) {
                devices.add(Device("manual-${devices.size + 1}", name.trim(), address.trim(), "Не определена", DeviceState.UNKNOWN, note = "Ожидает сопряжения"))
                name = ""; address = ""; showAdd = false; page = "Устройства"; feedback = "Устройство добавлено в локальный список"
            }
        }) { Text("Добавить") } },
        dismissButton = { TextButton(onClick = { showAdd = false }) { Text("Отмена") } }
    )
}

@Composable private fun SummaryCard(title: String, value: String, modifier: Modifier = Modifier) {
    Card(modifier, colors = CardDefaults.cardColors(containerColor = Panel), shape = RoundedCornerShape(16.dp)) {
        Column(Modifier.padding(12.dp)) { Text(title, color = Color.LightGray, style = MaterialTheme.typography.labelSmall); Text(value, style = MaterialTheme.typography.headlineSmall, fontWeight = FontWeight.Bold) }
    }
}

@Composable private fun DeviceList(devices: List<Device>, onSelect: (Device) -> Unit) {
    LazyColumn(verticalArrangement = Arrangement.spacedBy(8.dp), contentPadding = PaddingValues(vertical = 10.dp)) {
        items(devices, key = { it.id }) { d ->
            Card(Modifier.fillMaxWidth().clickable { onSelect(d) }, colors = CardDefaults.cardColors(containerColor = Panel)) {
                Row(Modifier.padding(14.dp), verticalAlignment = Alignment.CenterVertically) {
                    Icon(Icons.Default.Computer, null, tint = Accent, modifier = Modifier.size(28.dp))
                    Spacer(Modifier.width(12.dp))
                    Column(Modifier.weight(1f)) { Text(d.name, fontWeight = FontWeight.SemiBold); Text("${d.address} · ${d.os}", color = Color.LightGray, style = MaterialTheme.typography.bodySmall) }
                    Text("Не проверен", color = Color(0xFFFFC56D), style = MaterialTheme.typography.labelSmall)
                }
            }
        }
    }
}

@Composable private fun DeviceDetails(device: Device, onBack: () -> Unit, onAction: (String) -> Unit) {
    TextButton(onClick = onBack) { Icon(Icons.Default.ArrowBack, null); Text("К списку") }
    Card(colors = CardDefaults.cardColors(containerColor = Panel)) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text(device.address, color = Accent); Text(device.os); Text("Состояние: не проверено"); Text(device.note, color = Color.LightGray)
        }
    }
    Spacer(Modifier.height(14.dp))
    Text("Инструменты", style = MaterialTheme.typography.titleMedium)
    ActionTile("Паспорт сервера", "ОС, CPU, память, диски", Icons.Default.FactCheck) { onAction("Запрос паспорта пока недоступен: нет активного защищённого канала") }
    ActionTile("Мониторинг", "Нагрузка и состояние оборудования", Icons.Default.MonitorHeart) { onAction("Метрики появятся после интеграции Host API") }
    ActionTile("Резервное копирование", "Задания и результаты", Icons.Default.Backup) { onAction("Удалённый запуск резервирования пока не подключён") }
    ActionTile("Удалённый рабочий стол", "Просмотр и управление с разрешения пользователя", Icons.Default.DesktopWindows) { onAction("Удалённый экран через Relay ещё не реализован") }
    ActionTile("Перезагрузка", "Требует отдельного подтверждения на сервере", Icons.Default.RestartAlt) { onAction("Команда выключения/перезагрузки пока не подключена") }
}

@Composable private fun ActionTile(title: String, subtitle: String, icon: androidx.compose.ui.graphics.vector.ImageVector, action: () -> Unit) {
    Card(Modifier.fillMaxWidth().padding(vertical = 4.dp).clickable { action() }, colors = CardDefaults.cardColors(containerColor = Panel)) {
        Row(Modifier.padding(14.dp), verticalAlignment = Alignment.CenterVertically) {
            Icon(icon, null, tint = Accent); Spacer(Modifier.width(12.dp)); Column { Text(title, fontWeight = FontWeight.SemiBold); Text(subtitle, color = Color.LightGray, style = MaterialTheme.typography.bodySmall) }; Spacer(Modifier.weight(1f)); Icon(Icons.Default.ChevronRight, null, tint = Color.Gray)
        }
    }
}

@Composable private fun EmptyState(title: String, description: String, icon: androidx.compose.ui.graphics.vector.ImageVector) {
    Box(Modifier.fillMaxWidth().padding(top = 48.dp), contentAlignment = Alignment.Center) {
        Column(horizontalAlignment = Alignment.CenterHorizontally) { Icon(icon, null, tint = Accent, modifier = Modifier.size(42.dp)); Spacer(Modifier.height(12.dp)); Text(title, style = MaterialTheme.typography.titleLarge); Spacer(Modifier.height(8.dp)); Text(description, color = Color.LightGray) }
    }
}


@Composable
private fun AlexChatPage() {
    data class ChatLine(val fromAlex: Boolean, val text: String)
    var draft by remember { mutableStateOf("") }
    val messages = remember { mutableStateListOf(
        ChatLine(true, "Привет! Я Алекс. Могу помочь разобраться с неисправностью, объяснить предупреждение и предложить варианты исправления. Чат работает автономно: без облачных запросов. Пока мои ответы основаны на локальных диагностических правилах, а не на большой языковой модели.")
    ) }
    Column(Modifier.fillMaxSize()) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Icon(Icons.Default.SmartToy, null, tint = Accent, modifier = Modifier.size(30.dp))
            Spacer(Modifier.width(8.dp))
            Column { Text("Алекс", style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.Bold); Text("Автономный чат · локальные правила", color = Accent, style = MaterialTheme.typography.labelSmall) }
        }
        Spacer(Modifier.height(10.dp))
        LazyColumn(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            items(messages) { line ->
                Row(Modifier.fillMaxWidth(), horizontalArrangement = if (line.fromAlex) Arrangement.Start else Arrangement.End) {
                    Card(Modifier.widthIn(max = 320.dp), colors = CardDefaults.cardColors(containerColor = if (line.fromAlex) Panel else Color(0xFF25483F))) {
                        Text(line.text, Modifier.padding(12.dp), color = Color.White, style = MaterialTheme.typography.bodyMedium)
                    }
                }
            }
        }
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
            OutlinedTextField(value = draft, onValueChange = { draft = it }, modifier = Modifier.weight(1f), placeholder = { Text("Опиши проблему или задай вопрос…") }, maxLines = 4)
            IconButton(onClick = {
                val question = draft.trim()
                if (question.isNotEmpty()) {
                    messages.add(ChatLine(false, question))
                    messages.add(ChatLine(true, AlexOfflineAdvisor.reply(question)))
                    draft = ""
                }
            }) { Icon(Icons.Default.Send, contentDescription = "Отправить", tint = Accent) }
        }
        Text("Совет Алекса — не команда к выполнению. Изменения на серверах требуют отдельного подтверждения.", color = Color.LightGray, style = MaterialTheme.typography.labelSmall)
    }
}

private object AlexOfflineAdvisor {
    fun reply(question: String): String {
        val q = question.lowercase()
        return when {
            listOf("диск", "место", "свободн", "storage").any(q::contains) -> "Возможная проблема: заканчивается место на томе.

Вариант 1 — безопасный: просканировать каталоги и показать самые большие файлы, ничего не удаляя.
Вариант 2: проверить размеры журналов и временных папок, затем предложить архивирование.
Вариант 3: перенести старые резервные копии на другое хранилище после проверки их целостности.

Сначала нужны данные о томе и список крупных каталогов. Автоматически удалять файлы нельзя."
            listOf("памят", "ram", "memory").any(q::contains) -> "Если память постоянно занята, сначала соберите список процессов с потреблением RAM и динамику за 10–15 минут. Затем проверьте утечки памяти, пики нагрузки и доступность файла подкачки. Варианты: перезапуск конкретной службы в согласованное окно, исправление приложения или увеличение памяти. Не рекомендую завершать неизвестные процессы без проверки."
            listOf("процессор", "cpu", "нагрузк").any(q::contains) -> "При высокой загрузке CPU нужно определить процесс и длительность нагрузки. Вариант 1: снять список процессов и счётчики CPU. Вариант 2: сопоставить нагрузку с задачами резервирования, антивирусной проверкой и расписанием. Вариант 3: проверить журналы приложения. Не следует просто отключать службу, пока не установлена её роль."
            listOf("резерв", "backup", "копи").any(q::contains) -> "Для сбоя резервирования проверьте: доступность SMB-хранилища, права учётной записи, свободное место, сетевую доступность и журнал последнего задания. Варианты исправления: восстановить доступ, освободить/расширить хранилище или повторить копирование в отдельное задание. После копирования обязательна проверка целостности и тест восстановления."
            listOf("сеть", "интернет", "подключ", "ping", "dns").any(q::contains) -> "Для сетевой проблемы проверьте по порядку: физическое соединение и интерфейс, IP/шлюз, DNS-разрешение, доступность целевого порта и журнал брандмауэра. Не отключайте Firewall целиком. Пришлите адрес узла и текст ошибки — предложу точные проверки."
            listOf("ошибк", "сбой", "не работает", "упал", "служб").any(q::contains) -> "Чтобы предложить безопасное исправление, нужны имя компьютера, точный текст ошибки, время возникновения и связанные события Windows. Пока универсальный порядок такой: собрать журналы, определить затронутую службу/приложение, проверить недавние изменения, сделать резервную копию затрагиваемых данных и только затем выбрать действие. Пришлите текст ошибки — разберём её предметно."
            else -> "Я работаю автономно и пока использую встроенные диагностические правила. Опишите симптом, имя сервера и текст ошибки. Я предложу несколько безопасных вариантов проверки и исправления. Для анализа конкретных серверов следующий этап — подключить чат к телеметрии, событиям и базе знаний центрального управляющего компьютера."
        }
    }
}
