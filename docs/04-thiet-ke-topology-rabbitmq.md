# 04. Thiết kế Topology RabbitMQ

> **Đề tài 11:** Hệ thống gửi thông báo hàng loạt (Mass Notification System)  
> **Học phần:** Phát triển ứng dụng phân tán

---

## 1. Tổng quan & Sơ đồ Topology

Hệ thống sử dụng **RabbitMQ** (AMQP 0-9-1, thư viện `RabbitMQ.Client` v7.3.0 trên .NET 10) làm tầng truyền tải thông điệp bất đồng bộ giữa `Campaign.Api` (Producer / `OutboxDispatcher`) và cụm `Notification.Worker` (Competing Consumers).

Toàn bộ tên exchange, hàng đợi, routing key và AMQP headers được chuẩn hóa tập trung trong `src/Shared.Contracts/Constants/MessagingConstants.cs` để phía phát và phía nhận dùng chung một cấu hình đồng nhất:

- **1 Exchange trung tâm:** `notifications.exchange` (`type: direct`, `durable: true`, `autoDelete: false`).
- **3 Queue bền vững (`durable: true`, `exclusive: false`, `autoDelete: false`):**
  1. `notifications.send.queue` (routing key `send`) – hàng đợi chính cung cấp job cho nhiều Worker xử lý song song.
  2. `notifications.retry.queue` (routing key `retry`) – hàng đợi trì hoãn (delay queue) dùng `x-message-ttl` để chờ trước khi tự động đưa job quay lại hàng đợi chính.
  3. `notifications.dlq` (routing key `dlq`) – Dead-Letter Queue lưu giữ job vượt quá số lần tự động thử lại (`MaxAutoRetries`) hoặc bản tin lỗi định dạng (*poison message*).

```mermaid
flowchart LR
    Api["Campaign.Api / OutboxDispatcher (Publisher Confirms)"] -->|"routing key: send (persistent)"| Ex["Exchange: notifications.exchange (direct, durable)"]

    Ex -->|"binding: send"| SendQ["Queue: notifications.send.queue (durable)"]
    Ex -->|"binding: retry"| RetryQ["Queue: notifications.retry.queue (TTL = 5000ms)"]
    Ex -->|"binding: dlq"| Dlq["Queue: notifications.dlq (durable)"]

    SendQ -->|"Consume (BasicQos + Manual Ack)"| Workers["Notification.Worker #1..N"]
    Workers -.->|"Lỗi tạm thời: publish RetryAttempt + 1"| Ex
    Workers -.->|"Vượt MaxAutoRetries hoặc Poison Message: BasicNack(requeue: false)"| SendQ
    SendQ -.->|"Dead-letter (DLX -> dlq)"| Ex
    RetryQ -.->|"Hết TTL: Dead-letter (DLX -> send)"| Ex
```

---

## 2. Đặc tả chi tiết Exchange, Queues & Bindings

### 2.1. Exchange

| Tên Exchange | Kiểu (`Type`) | `Durable` | `AutoDelete` | Vai trò |
|---|---|---|---|---|
| `notifications.exchange` | `direct` | `true` | `false` | Định tuyến chính xác theo routing key (`send`, `retry`, `dlq`) giữa API, Worker, Retry Queue và DLQ. |

### 2.2. Queues & Dead-Letter Arguments

| Tên Queue | `Durable` | `Exclusive` | `AutoDelete` | Routing Key | Queue Arguments (`x-*`) |
|---|---|---|---|---|---|
| `notifications.send.queue` | `true` | `false` | `false` | `send` | `x-dead-letter-exchange = "notifications.exchange"`<br>`x-dead-letter-routing-key = "dlq"` |
| `notifications.retry.queue` | `true` | `false` | `false` | `retry` | `x-message-ttl = 5000` *(cấu hình qua `RabbitMq:RetryDelayMs`)*<br>`x-dead-letter-exchange = "notifications.exchange"`<br>`x-dead-letter-routing-key = "send"` |
| `notifications.dlq` | `true` | `false` | `false` | `dlq` | *(không gắn DLX để tránh vòng lặp dead-letter)* |

**Lý do chọn `x-message-ttl` ở mức Queue trên `notifications.retry.queue`:**
- Hàng đợi `notifications.retry.queue` **không có consumer** đọc trực tiếp; mọi bản tin vào đây chỉ nằm chờ đúng khoảng thời gian `RetryDelayMs` (mặc định `5000 ms`) rồi tự động hết hạn và được RabbitMQ đẩy qua `x-dead-letter-exchange` (`notifications.exchange`) với `x-dead-letter-routing-key = "send"` để quay về `notifications.send.queue`.
- Việc dùng một TTL đồng nhất ở mức queue giúp tránh hiện tượng **Head-of-Line (HoL) blocking** (bản tin TTL ngắn bị kẹt sau bản tin TTL dài ở đầu hàng đợi vì RabbitMQ chỉ kiểm tra hết hạn ở phần tử đầu queue).

---

## 3. Độ bền vững & Thuộc tính bản tin AMQP 0-9-1 (`BasicProperties`)

Để bảo đảm không mất job ngay cả khi container RabbitMQ bị dừng hoặc khởi động lại đột ngột, hệ thống áp dụng đồng bộ **3 điều kiện bền vững**:
1. **Durable Exchange:** `notifications.exchange` được khai báo `durable: true`.
2. **Durable Queues:** Cả 3 queue (`notifications.send.queue`, `notifications.retry.queue`, `notifications.dlq`) đều khai báo `durable: true` (kèm volume `rabbitmq-data` và `hostname: rabbitmq` cố định trong `docker-compose.yml`).
3. **Persistent Message:** Mỗi message khi phát đi đều đặt `DeliveryMode = DeliveryModes.Persistent` (`2`) để RabbitMQ ghi nội dung xuống đĩa.

### Thuộc tính `BasicProperties` chuẩn khi phát bản tin

| Thuộc tính / Header | Giá trị chuẩn | Mục đích |
|---|---|---|
| `ContentType` | `"application/json"` | Chuẩn hóa kiểu dữ liệu JSON payload của `NotificationJobMessage`. |
| `ContentEncoding` | `"utf-8"` | Bảo toàn tiếng Việt có dấu trong tiêu đề, nội dung thông báo. |
| `DeliveryMode` | `DeliveryModes.Persistent` (`2`) | Ghi bền vững bản tin xuống đĩa của broker. |
| `MessageId` | `message.MessageId.ToString()` | Định danh duy nhất lần phát bản tin (trùng `outbox_messages.id`). |
| `CorrelationId` | `message.CorrelationId` | Mã truy vết xuyên suốt giữa API, RabbitMQ và Worker. |
| `Timestamp` | `AmqpTimestamp(EnqueuedAtUtc.ToUnixTimeSeconds())` | Mốc thời gian đưa job vào hàng đợi. |
| Header `x-correlation-id` | `string` | Truy vết trực tiếp trong AMQP headers (hiển thị rõ trên RabbitMQ Management UI). |
| Header `x-retry-attempt` | `int` | Số lần tự động thử lại hiện tại (`0` ở lần đầu, tăng `1, 2...` khi qua retry queue). |
| Header `x-campaign-id` | `string` (`Guid`) | Hỗ trợ lọc/tra cứu theo chiến dịch trên broker khi debug. |
| Header `x-delivery-id` | `string` (`Guid`) | Liên kết nhanh tới bản ghi trong bảng `deliveries`. |

---

## 4. Cơ chế tin cậy ở phía Gửi (`Campaign.Api`)

Trong `Campaign.Api`, thành phần `OutboxDispatcher` phát `NotificationJobMessage` sang `notifications.exchange` thông qua thư viện `RabbitMQ.Client` v7.3.0 với các thiết lập bảo đảm không thất thoát:

- **Bật Publisher Confirms trên kênh phát:**
  ```csharp
  var channelOptions = new CreateChannelOptions(
      publisherConfirmationsEnabled: true,
      publisherConfirmationTrackingEnabled: true);
  await using IChannel channel = await connection.CreateChannelAsync(channelOptions, cancellationToken);
  ```
- **Bật cờ `mandatory: true` khi gọi `BasicPublishAsync`:** Nếu message không định tuyến được tới bất kỳ queue nào khớp routing key `send`, broker sẽ trả về thông báo lỗi thay vì âm thầm loại bỏ bản tin.
- **Đồng bộ với Transactional Outbox:** `OutboxDispatcher` chỉ đánh dấu `OutboxMessage.ProcessedAtUtc` sau khi `BasicPublishAsync` hoàn tất và nhận xác nhận *Publisher Confirm* thành công từ RabbitMQ. Nếu RabbitMQ tạm thời ngừng hoạt động, bản ghi Outbox giữ nguyên trạng thái chưa xử lý và sẽ được phát bù tự động khi broker phục hồi.

---

## 5. Cơ chế tin cậy & Chia tải ở phía Nhận (`Notification.Worker`)

Nhiều instance `Notification.Worker` cùng đăng ký tiêu thụ trên `notifications.send.queue` theo mô hình **Competing Consumers**:

- **Tắt tự động xác nhận (`autoAck: false`):** RabbitMQ chỉ xóa bản tin khỏi hàng đợi sau khi Worker xử lý xong và chủ động gửi xác nhận (`BasicAckAsync`). Nếu một Worker bị tắt đột ngột giữa chừng khi chưa ack, RabbitMQ tự động thu hồi bản tin về `notifications.send.queue` để cấp cho Worker khác.
- **Phân phối công bằng (`BasicQosAsync`):**
  ```csharp
  await channel.BasicQosAsync(
      prefetchSize: 0,
      prefetchCount: workerOptions.PrefetchCount,
      global: false,
      cancellationToken: stoppingToken);
  ```
  Giới hạn số message chưa ack tối đa trên mỗi Worker (mặc định `10`), tránh tình trạng một Worker rảnh còn một Worker khác bị dồn quá nhiều job chưa xử lý.

### Bảng quy tắc phản hồi của Worker

| Tình huống xử lý | Hành động với PostgreSQL | Phản hồi với RabbitMQ |
|---|---|---|
| **1. Gửi thành công** hoặc bản ghi đã ở trạng thái `Sent` (idempotent) | Cập nhật `Status = Sent`, `SentAtUtc`, `ProcessedByWorker` (nếu đang `Pending`) và kiểm tra hoàn tất chiến dịch. | `BasicAckAsync(deliveryTag, multiple: false)` |
| **2. Gửi thất bại tạm thời** và `RetryAttempt < MaxAutoRetries` | Tăng `AttemptCount`, lưu `LastError` và `LastAttemptAtUtc`. | Publish bản sao với `RetryAttempt + 1` tới `notifications.exchange` (routing key `retry`), sau đó `BasicAckAsync` bản gốc. |
| **3. Vượt quá `MaxAutoRetries`** | Cập nhật `Status = Failed`, ghi `LastError`, kiểm tra chuyển chiến dịch sang `Completed` nếu hết `Pending`. | `BasicNackAsync(deliveryTag, multiple: false, requeue: false)` → RabbitMQ tự định tuyến sang `notifications.dlq`. |
| **4. Poison Message** (JSON hỏng / thiếu contract không thể deserialize) | Ghi log lỗi kèm raw payload để kiểm tra. | `BasicNackAsync(deliveryTag, multiple: false, requeue: false)` → đẩy thẳng sang `notifications.dlq`, không làm nghẽn hàng đợi chính. |

---

## 6. Quy tắc khai báo Topology Idempotent & Biến môi trường

### 6.1. Khai báo Idempotent ở cả hai đầu
Cả `Campaign.Api` (khi khởi tạo Publisher) và `Notification.Worker` (khi khởi tạo Consumer) đều gọi **cùng một hàm khai báo topology idempotent** (`ExchangeDeclareAsync`, `QueueDeclareAsync`, `QueueBindAsync`) sử dụng chính xác cùng một bộ hằng số trong `MessagingConstants`:
- **Lợi ích 1:** Bất kể `Campaign.Api` hay `Notification.Worker` khởi động trước, exchange và các queue đều đã tồn tại sẵn, không xảy ra lỗi `404 NOT_FOUND`.
- **Lợi ích 2:** Do tham số `durable`, `x-dead-letter-*`, `x-message-ttl` giống hệt nhau ở mọi service, không xảy ra lỗi xung đột khai báo `406 PRECONDITION_FAILED`.

### 6.2. Tham số cấu hình môi trường (`RabbitMqOptions`)

| Biến môi trường | Giá trị mặc định (Docker) | Mô tả |
|---|---|---|
| `RabbitMq__HostName` | `rabbitmq` *(hoặc `localhost` khi chạy ngoài Docker)* | Tên host / Docker service name của RabbitMQ. |
| `RabbitMq__Port` | `5672` | Cổng AMQP 0-9-1. |
| `RabbitMq__VirtualHost` | `/` | Virtual host kết nối trên broker. |
| `RabbitMq__UserName` | `notification_rmq` | Tài khoản đăng nhập RabbitMQ. |
| `RabbitMq__Password` | *(lấy từ `.env`)* | Mật khẩu đăng nhập RabbitMQ. |
| `RabbitMq__RetryDelayMs` | `5000` | Thời gian chờ (`x-message-ttl`, tính bằng ms) trên `notifications.retry.queue`. |

---

## 7. Bước triển khai tiếp theo

Các bước cài đặt kỹ thuật dựa trên thiết kế topology này:
1. **Ngày 08/12 (Issue #14):** Tích hợp `RabbitMQ.Client` vào `Campaign.Api`, cài đặt lớp `RabbitMqTopologyInitializer` và `RabbitMqNotificationPublisher` hỗ trợ *Publisher Confirms* cùng cấu hình qua biến môi trường.
2. **Ngày 09/12 – 10/12 (Issues #15 – #16):** Cài đặt `POST /campaigns/{id}/start` sinh `Delivery (Pending)` + `OutboxMessage` trong một transaction và `OutboxDispatcher` phát job lên `notifications.exchange`.
