---
description: Đưa bản mới của Worker và trang trình chiếu lên Cloudflare, kiểm tra 2 TV nhận bản mới, và quay về bản cũ nếu cần.
---

# Cập nhật máy chủ và trang chiếu

**Ai làm:** bộ phận IT, người có tài khoản Cloudflare · **Khi nào:** khi có bản mới của thư mục `worker` · **Mất khoảng:** 15 phút

Bản 2 của máy chủ (đi cùng phần mềm 1.0.3) thêm ba việc:

* **TV mở được trang chiếu khi chưa có mạng.** TV tự bật lúc 8:00, đôi khi trước khi Wi-Fi kết nối xong, và trình duyệt rơi về trang trống. Trang chiếu bản 2 lưu sẵn một bản trên TV (file `sw.js`), nên vẫn mở và chiếu ảnh đã lưu, có mạng thì tự cập nhật.
* **Trang chiếu tự phục hồi.** Thử lại khi mất mạng, bỏ qua file lỗi hoặc video đứng hình quá 20 giây, mỗi giờ tự tải lại để trình duyệt của TV nhả bộ nhớ.
* **Theo dõi TV.** Mỗi phút trang chiếu báo về máy chủ (`POST /heartbeat`). Phần mềm đọc `GET /status` để hiện chấm trạng thái trên thẻ TV và mục **Tín hiệu từ TV** trong **Chẩn đoán**.

{% hint style="info" %}
**Trước khi bắt đầu:** cần máy có Node.js, thư mục `worker` của dự án (không nằm trong kho mã công khai), và tài khoản Cloudflare quản lý Worker `signage`. Phần mềm 1.0.3 vẫn chạy bình thường với máy chủ bản cũ, chỉ chưa có phần theo dõi TV.
{% endhint %}

{% stepper %}
{% step %}
### Đưa Worker mới lên

Mở PowerShell trong thư mục `worker`, rồi chạy:

```powershell
npx wrangler@4 login               # mở trình duyệt để đăng nhập Cloudflare, chỉ lần đầu
npx wrangler@4 deploy
```

Kết quả có dòng `Deployed signage triggers` và địa chỉ `https://signage.vienba.workers.dev`. Mã API (secret `API_KEY`) giữ nguyên, không cần nhập lại.
{% endstep %}

{% step %}
### Đưa trang chiếu và file lưu sẵn lên kho

Trong cùng thư mục, chạy:

```powershell
npx wrangler@4 r2 object put signage-vienba/index.html --file=index.html --content-type="text/html; charset=utf-8" --remote
npx wrangler@4 r2 object put signage-vienba/sw.js --file=sw.js --content-type="text/javascript; charset=utf-8" --remote
```

Mỗi lệnh kết thúc bằng `Upload complete`.
{% endstep %}

{% step %}
### Kiểm tra

1. Mở `https://signage.vienba.workers.dev/status` trong trình duyệt. Thấy `{"now":…,"screens":{…}}` là Worker mới đã chạy.
2. Tắt rồi bật từng TV bằng remote để TV mở trang chiếu bản mới.
3. Sau 1–2 phút, mở phần mềm, bấm **Chẩn đoán**. Mục **Tín hiệu từ TV** phải báo cả hai TV **đang chiếu**. Thẻ **TV 1**, **TV 2** có chấm xanh.
{% endstep %}
{% endstepper %}

{% hint style="success" %}
**Kết quả:** sáng hôm sau, nếu TV bật lúc 8:00 khi chưa có Wi-Fi, trang chiếu vẫn mở. Nhật ký của từng TV (mở trang lúc nào, có mạng hay không, file nào bị bỏ qua) nằm trong kết quả **Chẩn đoán** > **Chép kết quả**.
{% endhint %}

## Bản 3: ảnh tạm thời theo ngày

Bản 3 của máy chủ thêm việc hẹn ngày cho từng ảnh (xem [Chiếu ảnh tạm thời theo ngày](../su-dung/chieu-tam-thoi.md)). Máy chủ cắt danh sách `/manifest.json?screen=<số TV>` theo ngày, nên **trang chiếu và `sw.js` không đổi**: chỉ cần đưa Worker lên, không phải đưa lại `index.html` hay `sw.js` lên kho. Hai TV và các bản phần mềm cũ chạy y như trước với ảnh không hẹn ngày.

Thêm các địa chỉ sau (đều cần mã API trừ địa chỉ đọc):

| Lệnh | Cần mã | Việc |
| --- | --- | --- |
| `POST /upload?name=&from=&to=&mode=&purge=` | có | đưa lên kèm ngày; `from`, `to` là mili-giây từ 1970 (UTC), `mode` là `replace` hoặc `add`, `purge=1` là tự xóa sau khi hết hạn |
| `PUT /schedule?name=&from=&to=&mode=&purge=` | có | đặt hoặc đổi ngày cho file đã có |
| `DELETE /schedule?name=` | có | bỏ ngày, file chiếu bình thường |
| `GET /schedule.json?screen=` | không | mọi file của TV, ngày của từng file, giờ của máy chủ; trả 404 ở máy chủ trước bản 3 |

Ngày của từng TV nằm trong `status/schedule-screen<số TV>.json` trong kho (cùng thư mục `status/` với tín hiệu TV, nên không lọt vào danh sách chiếu và không tải về được). Máy chủ không có đồng hồ riêng: việc xóa ảnh hết hạn chạy khi TV hoặc phần mềm hỏi danh sách, sau khi hết hạn 15 phút, và chỉ xóa file được đưa lên với `purge=1`.

{% hint style="warning" %}
**Thứ tự bắt buộc: máy chủ trước, phần mềm sau.** Phần mềm có ô **Chiếu tạm thời** tự kiểm tra máy chủ trước khi đưa file lên (hỏi `/schedule.json`), và từ chối nếu là máy chủ cũ. Lý do: máy chủ cũ bỏ qua tham số ngày và sẽ chiếu ảnh tạm thời mãi mãi.
{% endhint %}

{% stepper %}
{% step %}
### Đưa Worker bản 3 lên

```powershell
npx wrangler@4 deploy
```
{% endstep %}

{% step %}
### Kiểm tra

Mở `https://signage.vienba.workers.dev/schedule.json?screen=1`. Thấy `{"v":3,"now":…,"files":[…],"items":{}}` là máy chủ đã là bản 3. Hai TV vẫn chiếu như trước (mở `/manifest.json` để thấy danh sách không đổi).
{% endstep %}

{% step %}
### Phát hành phần mềm

Chỉ sau bước 2 mới phát hành phần mềm có ô **Chiếu tạm thời**, xem [Phát hành bản mới](phat-hanh.md).
{% endstep %}
{% endstepper %}

{% hint style="danger" %}
**Quay về bản 2 khi đang có ảnh hẹn ngày:** bản 2 không biết ngày, nên mọi ảnh đã hẹn (cả ảnh chưa tới ngày, cả ảnh đã hết hạn nhưng chưa bị xóa) sẽ chiếu cùng lúc, mọi ngày. Trước khi quay về, vào phần mềm xóa các ảnh tạm thời hoặc bấm **Bỏ hẹn giờ** rồi chọn **Xóa** từng ảnh. Ảnh đã bị máy chủ tự xóa sau khi hết hạn không lấy lại được.
{% endhint %}

## Quay về bản cũ

Bản trước khi cập nhật được giữ trong `worker\previous` (`worker-v1.js`, `index-v1.html`). Chép `worker-v1.js` vào `src\worker.js` rồi chạy lại bước 1; đưa `index-v1.html` lên làm `index.html` như bước 2. File `sw.js` để lại cũng không ảnh hưởng.

## Lỗi thường gặp

<details>

<summary>Mở /status thấy Not found</summary>

**Nguyên nhân:** Worker trên Cloudflare vẫn là bản cũ.

**Cách khắc phục:** chạy lại bước 1 và xem lỗi `wrangler` báo ra. Thường gặp nhất là chưa đăng nhập đúng tài khoản Cloudflare (`npx wrangler@4 whoami`).

</details>

<details>

<summary>Chẩn đoán báo một TV chưa gửi tín hiệu lần nào</summary>

**Nguyên nhân:** TV vẫn đang mở trang chiếu bản cũ, hoặc đang ở trang trình duyệt trống.

**Cách khắc phục:** tắt rồi bật TV bằng remote, chờ 2 phút rồi bấm **Chạy lại** trong **Chẩn đoán**.

</details>
