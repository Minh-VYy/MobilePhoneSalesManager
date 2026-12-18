// ============================================================================
// PHONESTORE — CƠ SỞ DỮ LIỆU PHI QUAN HỆ (MONGODB)
// Học phần: Cơ sở dữ liệu Phi quan hệ (NoSQL · MongoDB)
// Database: PhoneStoreNoSQL
// Hướng dẫn chạy: Mở mongosh hoặc tab MONGOSH trong MongoDB Compass rồi chạy tệp này.
// ============================================================================

use('PhoneStoreNoSQL');

// ----------------------------------------------------------------------------
// 1. TẠO 11 COLLECTIONS KÈM RÀNG BUỘC $jsonSchema VALIDATOR
// ----------------------------------------------------------------------------
const schemas = {
  products: {
    bsonType: 'object',
    required: ['_id', 'tenSP', 'maHang', 'tenHang', 'giaBan', 'soLuongTon', 'thongSo'],
    properties: {
      _id: { bsonType: 'string', minLength: 2, maxLength: 64 },
      tenSP: { bsonType: 'string', minLength: 1 },
      maHang: { bsonType: 'string', minLength: 2 },
      tenHang: { bsonType: 'string', minLength: 1 },
      giaBan: { bsonType: ['double', 'int', 'long', 'decimal'], minimum: 0 },
      soLuongTon: { bsonType: 'int', minimum: 0 },
      thongSo: {
        bsonType: 'object',
        properties: {
          manHinh: { bsonType: 'string' },
          ram: { bsonType: 'string' },
          boNhoTrong: { bsonType: 'string' },
          pin: { bsonType: 'string' },
          chip: { bsonType: 'string' }
        }
      },
      variant: { bsonType: 'object' }
    }
  },
  orders: {
    bsonType: 'object',
    required: ['_id', 'accountId', 'status', 'customerName', 'phone', 'items', 'history', 'payment'],
    properties: {
      _id: { bsonType: 'string', minLength: 5 },
      accountId: { bsonType: 'string', minLength: 1 },
      status: { enum: ['Pending', 'Confirmed', 'Shipping', 'Delivered', 'Cancelled'] },
      customerName: { bsonType: 'string', minLength: 1 },
      items: { bsonType: 'array', minItems: 1 },
      payment: {
        bsonType: 'object',
        required: ['method', 'status', 'amount'],
        properties: {
          method: { enum: ['COD', 'VNPAY', 'VIETQR'] },
          status: { enum: ['Unpaid', 'Paid', 'Failed', 'Expired', 'Cancelled', 'PaidLate'] },
          amount: { bsonType: ['double', 'int', 'long', 'decimal'], minimum: 0 }
        }
      }
    }
  },
  invoices: {
    bsonType: 'object',
    required: ['_id', 'ngayLap', 'khachHang', 'chiTiet', 'tongTien'],
    properties: {
      _id: { bsonType: 'string', minLength: 2 },
      khachHang: { bsonType: 'object', required: ['tenKH'] },
      chiTiet: { bsonType: 'array', minItems: 1 },
      tongTien: { bsonType: ['double', 'int', 'long', 'decimal'], minimum: 0 }
    }
  },
  accounts: {
    bsonType: 'object',
    required: ['_id', 'username', 'email', 'role', 'passwordHash'],
    properties: {
      _id: { bsonType: 'string', minLength: 1 },
      username: { bsonType: 'string', minLength: 3 },
      email: { bsonType: 'string', minLength: 3 },
      role: { enum: ['Admin', 'User'] },
      passwordHash: { bsonType: 'string', minLength: 10 }
    }
  },
  stock_units: {
    bsonType: 'object',
    required: ['_id', 'productId', 'status', 'registeredAt'],
    properties: {
      _id: { bsonType: 'string', minLength: 3, maxLength: 80 },
      productId: { bsonType: 'string', minLength: 1 },
      status: { enum: ['Available', 'Reserved', 'Sold'] }
    }
  },
  vouchers: {
    bsonType: 'object',
    required: ['_id', 'title', 'discountType', 'discountValue', 'status'],
    properties: {
      _id: { bsonType: 'string', minLength: 3, maxLength: 32 },
      discountType: { enum: ['FixedAmount', 'Percentage'] },
      discountValue: { bsonType: ['double', 'int', 'long', 'decimal'], minimum: 1 },
      status: { enum: ['unused', 'disabled'] },
      productIds: { bsonType: 'array', items: { bsonType: 'string' } }
    }
  },
  bank_accounts: {
    bsonType: 'object',
    required: ['_id', 'bankCode', 'bankName', 'accountNumber', 'accountName'],
    properties: {
      _id: { bsonType: 'string', minLength: 2 },
      accountNumber: { bsonType: 'string', minLength: 4, maxLength: 32 },
      isDefault: { bsonType: 'bool' },
      isActive: { bsonType: 'bool' }
    }
  },
  banners: {
    bsonType: 'object',
    required: ['_id', 'tieuDe', 'thuTu', 'dangHienThi'],
    properties: {
      _id: { bsonType: 'string', minLength: 1 },
      thuTu: { bsonType: 'int', minimum: 1 },
      dangHienThi: { bsonType: 'bool' }
    }
  },
  news: {
    bsonType: 'object',
    required: ['_id', 'tieuDe', 'danhMuc', 'ngayDang'],
    properties: {
      _id: { bsonType: 'string', minLength: 2 },
      luotXem: { bsonType: 'int', minimum: 0 },
      noiBat: { bsonType: 'bool' }
    }
  },
  support_chats: {
    bsonType: 'object',
    required: ['_id', 'name', 'messages'],
    properties: {
      _id: { bsonType: 'string', minLength: 1 },
      messages: { bsonType: 'array' }
    }
  },
  reviews: {
    bsonType: 'object',
    required: ['_id', 'productId', 'accountId', 'rating', 'content'],
    properties: {
      rating: { bsonType: 'int', minimum: 1, maximum: 5 },
      content: { bsonType: 'string', minLength: 1, maxLength: 1200 }
    }
  }
};

for (const [name, schema] of Object.entries(schemas)) {
  try {
    db.createCollection(name, {
      validator: { $jsonSchema: schema },
      validationLevel: 'moderate',
      validationAction: 'error'
    });
  } catch (e) {
    db.runCommand({
      collMod: name,
      validator: { $jsonSchema: schema },
      validationLevel: 'moderate',
      validationAction: 'error'
    });
  }
}

// ----------------------------------------------------------------------------
// 2. TẠO INDEX CHUẨN NOSQL (Unique, Compound, Sparse, Text Search)
// ----------------------------------------------------------------------------
db.products.createIndex({ maHang: 1, giaBan: 1 }, { name: 'idx_products_brand_price' });
db.products.createIndex({ soLuongTon: 1 }, { name: 'idx_products_stock' });
db.products.createIndex({ 'variant.modelSeries': 1 }, { name: 'idx_products_series' });
db.products.createIndex({ tenSP: 'text', moTa: 'text', 'thongSo.chip': 'text' }, { name: 'idx_products_text' });

db.accounts.createIndex({ usernameLower: 1 }, { name: 'uq_accounts_username', unique: true });
db.accounts.createIndex({ emailLower: 1 }, { name: 'uq_accounts_email', unique: true });
db.accounts.createIndex({ role: 1, createdAt: -1 }, { name: 'idx_accounts_role_created' });

db.orders.createIndex({ accountId: 1, createdAt: -1 }, { name: 'idx_orders_account_created' });
db.orders.createIndex({ status: 1, createdAt: -1 }, { name: 'idx_orders_status_created' });
db.orders.createIndex({ accountId: 1, checkoutToken: 1 }, { name: 'idx_orders_checkout_token' });
db.orders.createIndex({ 'payment.method': 1, 'payment.status': 1 }, { name: 'idx_orders_payment' });

db.invoices.createIndex({ ngayLap: -1 }, { name: 'idx_invoices_date' });
db.invoices.createIndex({ checkoutToken: 1 }, { name: 'idx_invoices_token' });

db.stock_units.createIndex({ productId: 1, status: 1 }, { name: 'idx_units_product_status' });
db.stock_units.createIndex({ reference: 1 }, { name: 'idx_units_reference' });
db.stock_units.createIndex({ alternateCode: 1 }, { name: 'idx_units_alternate', sparse: true });

db.vouchers.createIndex({ status: 1, isPublic: 1, expiryDate: 1 }, { name: 'idx_vouchers_active' });
db.bank_accounts.createIndex({ accountNumber: 1 }, { name: 'idx_banks_account_number' });
db.banners.createIndex({ dangHienThi: 1, thuTu: 1 }, { name: 'idx_banners_order' });
db.news.createIndex({ danhMuc: 1, ngayDang: -1 }, { name: 'idx_news_category_date' });
db.news.createIndex({ tieuDe: 'text', tomTat: 'text', noiDung: 'text' }, { name: 'idx_news_text' });
db.support_chats.createIndex({ updatedAt: -1 }, { name: 'idx_chats_updated' });
db.reviews.createIndex({ productId: 1, createdAt: -1 }, { name: 'idx_reviews_product_date' });

print('Đã khởi tạo thành công 11 Collections kèm $jsonSchema và toàn bộ Indexes cho PhoneStoreNoSQL!');

// ----------------------------------------------------------------------------
// 3. CÁC CÂU TRUY VẤN & AGGREGATION PIPELINE MẪU ĐỂ BÁO CÁO / DEMO
// ----------------------------------------------------------------------------

// Q1. Lọc điện thoại Apple có giá >= 25.000.000 VNĐ
// db.products.find({ maHang: 'APPLE', giaBan: { $gte: 25000000 } });

// Q2. Tìm sản phẩm dùng chip Snapdragon (truy vấn trường lồng nhau thongSo.chip)
// db.products.find({ 'thongSo.chip': { $regex: 'Snapdragon', $options: 'i' } });

// Q3. Thống kê số phiên bản, tổng tồn kho & giá TB theo từng hãng ($group + $sort)
// db.products.aggregate([
//   { $group: { _id: '$tenHang', soPhienBan: { $sum: 1 }, tongTonKho: { $sum: '$soLuongTon' }, giaTrungBinh: { $avg: '$giaBan' }, giaTriTonKho: { $sum: { $multiply: ['$giaBan', '$soLuongTon'] } } } },
//   { $sort: { tongTonKho: -1 } }
// ]);

// Q4. Top 5 sản phẩm bán chạy tại quầy POS ($unwind mảng nhúng chiTiet[] + $group)
// db.invoices.aggregate([
//   { $unwind: '$chiTiet' },
//   { $group: { _id: '$chiTiet.maSP', tenSP: { $first: '$chiTiet.tenSP' }, soMayDaBan: { $sum: '$chiTiet.soLuong' }, doanhThuPOS: { $sum: '$chiTiet.thanhTien' } } },
//   { $sort: { doanhThuPOS: -1 } },
//   { $limit: 5 }
// ]);

// Q5. Nối đơn hàng VietQR với ngân hàng nhận tiền ($lookup + $project)
// db.orders.aggregate([
//   { $match: { 'payment.method': 'VIETQR' } },
//   { $lookup: { from: 'bank_accounts', localField: 'payment.bankAccountId', foreignField: '_id', as: 'nganHangNhan' } },
//   { $project: { customerName: 1, status: 1, paymentStatus: '$payment.status', amount: '$payment.amount', bank: { $arrayElemAt: ['$nganHangNhan.bankName', 0] }, accountNumber: { $arrayElemAt: ['$nganHangNhan.accountNumber', 0] } } }
// ]);
